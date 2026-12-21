using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace EspDeck.Core.Flashing;

public sealed class FlashException(string message) : Exception(message);

/// <summary>Ce que le programme d'amorçage de la puce dit de la carte.</summary>
/// <param name="FlashId">Identifiant JEDEC : fabricant (octet bas), type, taille.</param>
public sealed record ChipReport(string Chip, int ChipId, bool SecureBoot, bool Encrypted, int FlashBytes, uint FlashId);

/// <summary>
/// Lit et écrit toute la flash d'un ESP32-S3 par son programme d'amorçage, quel que soit le programme installé.
/// Protocole : https://docs.espressif.com/projects/esptool/en/latest/esp32s3/advanced-topics/serial-protocol.html
/// Un petit programme d'Espressif (stub) est d'abord chargé en RAM : sans lui, la lecture prendrait plus d'une heure.
/// Appels bloquants : à utiliser hors du thread d'interface.
/// </summary>
public sealed class EspFlasher(IFlashPort port) : IDisposable
{
    public const int RomBaudRate = 115200;
    public const int FlashSize = 16 * 1024 * 1024;

    private const int FastBaudRate = 921600;
    private const int ChipIdEsp32S3 = 9;
    private const int Segment = 1024 * 1024; // vérifié et, au besoin, recommencé séparément
    private const int WriteBlock = 0x4000;
    private const int RamBlock = 0x1800;
    private const int Sector = 0x1000;
    private const int Attempts = 3;

    private enum Op : byte
    {
        MemBegin = 0x05, MemEnd = 0x06, MemData = 0x07, Sync = 0x08, WriteReg = 0x09, ReadReg = 0x0A,
        SpiSetParams = 0x0B, SpiAttach = 0x0D, ChangeBaud = 0x0F,
        DeflBegin = 0x10, DeflData = 0x11, DeflEnd = 0x12, FlashMd5 = 0x13, SecurityInfo = 0x14, ReadFlash = 0xD2,
    }

    private sealed record Stub(uint Entry, byte[] Text, uint TextStart, byte[] Data, uint DataStart);

    private readonly SlipReader _slip = new(port);
    private bool _stubRunning;

    /// <summary>Passe la carte en mode programmation et vérifie que c'est bien le bon modèle. N'écrit rien dans la flash.</summary>
    public void Connect(CancellationToken ct = default)
    {
        EnterBootloader(ct);
        CheckSecurity();
        StartStub();
        Command(Op.ChangeBaud, Words(FastBaudRate, RomBaudRate));
        port.BaudRate = FastBaudRate;
        Thread.Sleep(50);
        Drain();
        Command(Op.SpiAttach, Words(0));
        int size = ReadFlashSize();
        if (size != FlashSize) throw new FlashException($"cette carte a {size / 1024 / 1024} Mo de mémoire au lieu de 16 : ce n'est pas le bon modèle");
        Command(Op.SpiSetParams, Words(0, FlashSize, 64 * 1024, Sector, 256, 0xFFFF));
    }

    /// <summary>
    /// Diagnostic : identifie la puce et sa mémoire depuis le programme d'amorçage, sans rien écrire, puis redémarre
    /// la carte. Marche même si le firmware installé ne démarre pas.
    /// </summary>
    public ChipReport Identify(CancellationToken ct = default)
    {
        EnterBootloader(ct);
        var info = Command(Op.SecurityInfo, []).Data;
        int chipId = info.Length >= 16 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(12)) : -1;
        bool secureBoot = info.Length > 0 && (info[0] & 1) != 0;
        bool encrypted = info.Length > 4 && int.PopCount(info[4]) % 2 == 1;
        int flash = 0;
        uint flashId = 0;
        if (chipId == ChipIdEsp32S3)
        {
            Command(Op.SpiAttach, Words(0, 0)); // le programme d'amorçage attend deux mots
            flashId = ReadFlashId();
            int power = (int)(flashId >> 16 & 0xFF);
            flash = power is >= 18 and <= 28 ? 1 << power : 0;
        }
        Reset();
        return new ChipReport(chipId == ChipIdEsp32S3 ? "ESP32-S3" : $"autre puce (identifiant {chipId})", chipId, secureBoot, encrypted,
                              flash, flashId);
    }

    /// <summary>Copie toute la flash.</summary>
    public void Backup(Stream output, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        for (int offset = 0; offset < FlashSize; offset += Segment)
        {
            int start = offset;
            output.Write(Retry(() => ReadSegment(start, Segment, progress, ct)));
        }
    }

    /// <summary>Écrit une image à partir du début de la flash et vérifie chaque morceau.</summary>
    public void Write(byte[] image, IProgress<double>? progress = null)
    {
        CheckImage(image);
        for (int offset = 0; offset < image.Length; offset += Segment)
        {
            int start = offset;
            Retry(() =>
            {
                WriteSegment(start, image.AsSpan(start, Math.Min(Segment, image.Length - start)), image.Length, progress);
                return true;
            });
        }
    }

    /// <summary>Redémarre la carte sur le programme installé.</summary>
    public void Reset()
    {
        port.SetLines(resetLow: true, bootLow: false);
        Thread.Sleep(100);
        port.SetLines(resetLow: false, bootLow: false);
    }

    /// <summary>Refuse ce qui ne peut pas démarrer : autre puce, ou firmware seul (sans programme d'amorçage ni partitions).</summary>
    public static void CheckImage(byte[] image)
    {
        if (image.Length is <= 0x8002 or > FlashSize || image.Length % 4 != 0
            || image[0] != 0xE9 || BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(12)) != ChipIdEsp32S3
            || image[0x8000] != 0xAA || image[0x8001] != 0x50)
            throw new FlashException("ce fichier n'est pas une image complète pour ESP32-S3");
    }

    public void Dispose() => port.Dispose();

    // --- Connexion ---

    private void EnterBootloader(CancellationToken ct)
    {
        var sync = new byte[36];
        Array.Fill(sync, (byte)0x55);
        new byte[] { 0x07, 0x07, 0x12, 0x20 }.CopyTo(sync, 0);

        for (int attempt = 0; attempt < 7; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            // IO0 au niveau bas pendant le redémarrage : mode programmation
            port.SetLines(resetLow: true, bootLow: false);
            Thread.Sleep(100);
            port.SetLines(resetLow: false, bootLow: true);
            Thread.Sleep(attempt % 2 == 0 ? 50 : 550);
            port.SetLines(resetLow: false, bootLow: false);
            Drain();
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    Command(Op.Sync, sync, timeoutMs: 150);
                    Drain(); // l'amorçage répond plusieurs fois
                    return;
                }
                catch (FlashException)
                {
                    // pas encore prêt
                }
            }
        }
        throw new FlashException("la carte ne répond pas. Maintenez son bouton BOOT, appuyez sur RST, relâchez BOOT, puis réessayez");
    }

    private void CheckSecurity()
    {
        var info = Command(Op.SecurityInfo, []).Data;
        if (info.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(12)) != ChipIdEsp32S3)
            throw new FlashException("cette carte n'est pas un ESP32-S3");
        bool secureBoot = (info[0] & 1) != 0;
        bool encrypted = int.PopCount(info[4]) % 2 == 1;
        if (secureBoot || encrypted) throw new FlashException("cette carte est protégée : elle n'accepte que les programmes de son fabricant");
    }

    private void StartStub()
    {
        var stub = LoadStub();
        Upload(stub.Text, stub.TextStart);
        Upload(stub.Data, stub.DataStart);
        Command(Op.MemEnd, Words(0, stub.Entry));
        if (_slip.Read(3000) is not { } hello || !hello.AsSpan().SequenceEqual("OHAI"u8))
            throw new FlashException("le programme de lecture n'a pas démarré sur la carte");
        _stubRunning = true;
    }

    private static Stub LoadStub()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("stub-esp32s3.json")!;
        return JsonSerializer.Deserialize<Stub>(stream, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;
    }

    private void Upload(byte[] data, uint address)
    {
        int blocks = (data.Length + RamBlock - 1) / RamBlock;
        Command(Op.MemBegin, Words((uint)data.Length, (uint)blocks, RamBlock, address));
        for (int i = 0; i < blocks; i++) SendBlock(Op.MemData, data.AsSpan(i * RamBlock, Math.Min(RamBlock, data.Length - i * RamBlock)), i, 3000);
    }

    // Commande RDID de la mémoire : le 3e octet donne la taille (2^n)
    private int ReadFlashSize()
    {
        int power = (int)(ReadFlashId() >> 16 & 0xFF);
        return power is >= 18 and <= 28 ? 1 << power : 0;
    }

    /// <summary>Identifiant JEDEC de la mémoire : fabricant, type, puissance de 2 de la taille.</summary>
    private uint ReadFlashId()
    {
        const uint spi = 0x60002000, cmd = spi, usr = spi + 0x18, usr2 = spi + 0x20, misoLength = spi + 0x28, w0 = spi + 0x58;
        uint oldUsr = ReadRegister(usr), oldUsr2 = ReadRegister(usr2);
        WriteRegister(misoLength, 23);
        WriteRegister(usr, 1u << 31 | 1u << 28);
        WriteRegister(usr2, 7u << 28 | 0x9F);
        WriteRegister(w0, 0);
        WriteRegister(cmd, 1 << 18);
        for (int i = 0; (ReadRegister(cmd) & 1 << 18) != 0; i++)
            if (i == 10) throw new FlashException("la mémoire de la carte ne répond pas");
        uint id = ReadRegister(w0) & 0xFFFFFF;
        WriteRegister(usr, oldUsr);
        WriteRegister(usr2, oldUsr2);
        return id;
    }

    private uint ReadRegister(uint address) => Command(Op.ReadReg, Words(address)).Value;
    private void WriteRegister(uint address, uint value) => Command(Op.WriteReg, Words(address, value, uint.MaxValue, 0));

    // --- Flash ---

    private byte[] ReadSegment(int offset, int length, IProgress<double>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Command(Op.ReadFlash, Words((uint)offset, (uint)length, Sector, 64));
        var data = new byte[length];
        int received = 0;
        while (received < length)
        {
            // Une annulation laisse la carte en plein envoi ; le redémarrage final la remet en ordre
            ct.ThrowIfCancellationRequested();
            var packet = _slip.Read(3000) ?? throw new FlashException("lecture interrompue");
            if (packet.Length != Math.Min(Sector, length - received)) throw new FlashException("données incomplètes");
            packet.CopyTo(data, received);
            received += packet.Length;
            port.Write(SlipReader.Encode(Words((uint)received)));
            progress?.Report((double)(offset + received) / FlashSize);
        }
        if (_slip.Read(3000) is not { } digest || !digest.AsSpan().SequenceEqual(MD5.HashData(data)))
            throw new FlashException("données altérées pendant la lecture");
        return data;
    }

    private void WriteSegment(int offset, ReadOnlySpan<byte> data, int total, IProgress<double>? progress)
    {
        var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data);
        var bytes = packed.ToArray();
        int blocks = (bytes.Length + WriteBlock - 1) / WriteBlock;

        Command(Op.DeflBegin, Words((uint)data.Length, (uint)blocks, WriteBlock, (uint)offset, 0), timeoutMs: 10_000);
        for (int i = 0; i < blocks; i++)
        {
            // Un seul bloc compressé peut représenter beaucoup de mémoire à effacer
            SendBlock(Op.DeflData, bytes.AsSpan(i * WriteBlock, Math.Min(WriteBlock, bytes.Length - i * WriteBlock)), i, 60_000);
            progress?.Report((offset + (double)data.Length * (i + 1) / blocks) / total);
        }
        Command(Op.DeflEnd, Words(1), timeoutMs: 60_000); // 1 : ne pas redémarrer
        var digest = Command(Op.FlashMd5, Words((uint)offset, (uint)data.Length, 0, 0), timeoutMs: 20_000).Data;
        if (!digest.AsSpan().SequenceEqual(MD5.HashData(data))) throw new FlashException("la vérification de l'écriture a échoué");
    }

    private T Retry<T>(Func<T> action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (FlashException) when (attempt < Attempts)
            {
                Thread.Sleep(200);
                Drain();
            }
        }
    }

    // --- Échanges ---

    private void SendBlock(Op op, ReadOnlySpan<byte> data, int sequence, int timeoutMs)
    {
        var payload = new byte[16 + data.Length];
        Words((uint)data.Length, (uint)sequence, 0, 0).CopyTo(payload, 0);
        data.CopyTo(payload.AsSpan(16));
        byte checksum = 0xEF;
        foreach (byte b in data) checksum ^= b;
        Command(op, payload, checksum, timeoutMs);
    }

    private (uint Value, byte[] Data) Command(Op op, byte[] payload, uint checksum = 0, int timeoutMs = 3000)
    {
        var packet = new byte[8 + payload.Length];
        packet[1] = (byte)op;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2), (ushort)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), checksum);
        payload.CopyTo(packet, 8);
        port.Write(SlipReader.Encode(packet));

        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            var reply = _slip.Read((int)(deadline - Environment.TickCount64));
            if (reply is null) break;
            if (reply.Length < 8 || reply[0] != 1 || reply[1] != (byte)op) continue; // reste d'un échange précédent
            int statusLength = _stubRunning ? 2 : 4;
            int dataLength = reply.Length - 8 - statusLength;
            if (dataLength < 0) throw new FlashException($"réponse trop courte ({op})");
            if (reply[8 + dataLength] != 0) throw new FlashException($"refus de la carte ({op}, erreur {reply[9 + dataLength]})");
            return (BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(4)), reply[8..(8 + dataLength)]);
        }
        throw new FlashException($"pas de réponse de la carte ({op})");
    }

    private void Drain()
    {
        var buffer = new byte[4096];
        long deadline = Environment.TickCount64 + 3000;
        while (port.Read(buffer, 60) > 0 && Environment.TickCount64 < deadline) { }
        port.DiscardInput();
        _slip.Clear();
    }

    private static byte[] Words(params uint[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
        return bytes;
    }
}
