using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using EspDeck.Core.Flashing;

namespace EspDeck.Core.Tests;

public class EspFlasherTests
{
    /// <summary>ESP32-S3 simulé : amorçage en ROM, puis stub une fois chargé en RAM.</summary>
    private sealed class FakeChip : IFlashPort
    {
        public readonly byte[] Flash = new byte[EspFlasher.FlashSize];
        public uint ChipId = 9;
        public byte Flags, FlashIdPower = 24;
        public int CorruptReads, CorruptWrites, Resets;
        public bool Answers = true;

        private readonly Queue<byte> _output = new();
        private readonly List<byte> _input = [];
        private readonly Dictionary<uint, uint> _registers = [];
        private readonly MemoryStream _packed = new();
        private bool _escape, _stub, _bootLow, _resetLow;
        private int _writeOffset, _writeSize, _baud = EspFlasher.RomBaudRate, _wantedBaud = EspFlasher.RomBaudRate;
        private int _readPosition, _readEnd = -1, _readStart;

        public int BaudRate { set => _baud = value; }
        public void DiscardInput() => _output.Clear();
        public void Dispose() { }

        public void SetLines(bool resetLow, bool bootLow)
        {
            if (_resetLow && !resetLow)
            {
                Resets++;
                _stub = false;
                foreach (byte b in "démarrage..."u8) _output.Enqueue(b); // texte de la ROM
            }
            (_resetLow, _bootLow) = (resetLow, bootLow);
        }

        public int Read(byte[] buffer, int timeoutMs)
        {
            int n = 0;
            while (n < buffer.Length && _output.TryDequeue(out byte b)) buffer[n++] = b;
            if (n == 0) Thread.Sleep(Math.Min(timeoutMs, 5));
            return n;
        }

        public void Write(byte[] data)
        {
            Assert.Equal(_wantedBaud, _baud);
            foreach (byte b in data)
            {
                if (b == 0xC0)
                {
                    if (_input.Count > 0) Handle(_input.ToArray());
                    _input.Clear();
                }
                else if (b == 0xDB) _escape = true;
                else
                {
                    _input.Add(_escape ? (byte)(b == 0xDC ? 0xC0 : 0xDB) : b);
                    _escape = false;
                }
            }
        }

        private void Send(byte[] frame)
        {
            foreach (byte b in SlipReader.Encode(frame)) _output.Enqueue(b);
        }

        private void Reply(byte op, uint value = 0, byte[]? data = null, byte error = 0)
        {
            data ??= [];
            var status = new byte[_stub ? 2 : 4];
            if (error != 0) (status[0], status[1]) = (1, error);
            var frame = new byte[8 + data.Length + status.Length];
            (frame[0], frame[1]) = (1, op);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), (ushort)(data.Length + status.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), value);
            data.CopyTo(frame, 8);
            status.CopyTo(frame, 8 + data.Length);
            Send(frame);
        }

        private void Handle(byte[] frame)
        {
            if (!Answers) return;
            if (_readEnd >= 0 && frame.Length == 4)
            {
                Assert.Equal((uint)(_readPosition - _readStart), BinaryPrimitives.ReadUInt32LittleEndian(frame));
                SendNextSector();
                return;
            }
            uint Word(int i) => BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(8 + i * 4));
            byte op = frame[1];
            Assert.Equal(frame.Length - 8, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(2)));
            switch (op)
            {
                case 0x08:
                    for (int i = 0; i < 8; i++) Reply(op);
                    break;
                case 0x14:
                    var info = new byte[20];
                    info[0] = Flags;
                    BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(12), ChipId);
                    Reply(op, data: info);
                    break;
                case 0x07:
                    Reply(op, error: Checksum(frame) ? (byte)0 : (byte)7);
                    break;
                case 0x06:
                    Reply(op);
                    _stub = true;
                    Send("OHAI"u8.ToArray());
                    break;
                case 0x0F:
                    _wantedBaud = (int)Word(0);
                    Reply(op);
                    break;
                case 0x09:
                    _registers[Word(0)] = Word(1);
                    if (Word(0) == 0x60002000) (_registers[0x60002000], _registers[0x60002058]) = (0, (uint)FlashIdPower << 16 | 0x1234);
                    Reply(op);
                    break;
                case 0x0A:
                    Reply(op, _registers.GetValueOrDefault(Word(0)));
                    break;
                case 0x10:
                    (_writeSize, _writeOffset) = ((int)Word(0), (int)Word(3));
                    _packed.SetLength(0);
                    Reply(op);
                    break;
                case 0x11:
                    Assert.True(Checksum(frame));
                    _packed.Write(frame, 24, frame.Length - 24);
                    Reply(op);
                    break;
                case 0x12:
                    Assert.Equal(1u, Word(0));
                    _packed.Position = 0;
                    var plain = new MemoryStream();
                    new ZLibStream(_packed, CompressionMode.Decompress, leaveOpen: true).CopyTo(plain);
                    Assert.Equal(_writeSize, plain.Length);
                    plain.ToArray().CopyTo(Flash, _writeOffset);
                    if (CorruptWrites-- > 0) Flash[_writeOffset + 5] ^= 1;
                    Reply(op);
                    break;
                case 0x13:
                    Reply(op, data: MD5.HashData(Flash.AsSpan((int)Word(0), (int)Word(1))));
                    break;
                case 0xD2:
                    Reply(op);
                    _readStart = _readPosition = (int)Word(0);
                    _readEnd = _readStart + (int)Word(1);
                    SendNextSector();
                    break;
                default:
                    Reply(op);
                    break;
            }
        }

        private void SendNextSector()
        {
            if (_readPosition == _readEnd)
            {
                Send(MD5.HashData(Flash.AsSpan(_readStart, _readEnd - _readStart)));
                _readEnd = -1;
                return;
            }
            var sector = Flash.AsSpan(_readPosition, 4096).ToArray();
            if (_readPosition == _readStart && CorruptReads-- > 0) sector[9] ^= 1;
            _readPosition += 4096;
            Send(sector);
        }

        private static bool Checksum(byte[] frame)
        {
            byte sum = 0xEF;
            foreach (byte b in frame.AsSpan(24)) sum ^= b;
            return sum == frame[4];
        }
    }

    private static byte[] Image(int size = 1_500_000)
    {
        var image = new byte[size];
        new Random(1).NextBytes(image);
        image[0] = 0xE9;
        (image[12], image[13]) = (9, 0);
        (image[0x8000], image[0x8001]) = (0xAA, 0x50);
        return image;
    }

    [Fact]
    public void WritesImage_ThenReadsItBack_DespiteTransientErrors()
    {
        var chip = new FakeChip { CorruptReads = 1, CorruptWrites = 1 };
        var image = Image();
        using var flasher = new EspFlasher(chip);
        flasher.Connect();

        double progress = 0;
        flasher.Write(image, new Immediate(p => progress = p));
        Assert.Equal(1, progress, 3);
        Assert.Equal(image, chip.Flash[..image.Length]);

        var copy = new MemoryStream();
        flasher.Backup(copy, new Immediate(p => progress = p));
        Assert.Equal(1, progress, 3);
        Assert.Equal(chip.Flash, copy.ToArray());
    }

    [Fact]
    public void GivesUp_WhenWritesKeepFailing()
    {
        using var flasher = new EspFlasher(new FakeChip { CorruptWrites = 100 });
        flasher.Connect();
        Assert.Throws<FlashException>(() => flasher.Write(Image()));
    }

    [Theory]
    [InlineData(5, 0, 24)]  // ESP32-C3
    [InlineData(9, 1, 24)]  // démarrage sécurisé
    [InlineData(9, 0, 22)]  // 4 Mo de flash
    public void RefusesOtherBoards(int chipId, int flags, int power)
    {
        var chip = new FakeChip { ChipId = (uint)chipId, Flags = (byte)flags, FlashIdPower = (byte)power };
        using var flasher = new EspFlasher(chip);
        Assert.Throws<FlashException>(() => flasher.Connect());
    }

    [Fact]
    public void ReportsSilentBoard()
    {
        using var flasher = new EspFlasher(new FakeChip { Answers = false });
        Assert.Contains("BOOT", Assert.Throws<FlashException>(() => flasher.Connect()).Message);
    }

    [Fact]
    public void BackupCanBeCancelled()
    {
        using var flasher = new EspFlasher(new FakeChip());
        flasher.Connect();
        var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() =>
            flasher.Backup(Stream.Null, new Immediate(p => { if (p > 0.1) cancel.Cancel(); }), cancel.Token));
    }

    [Fact]
    public void RefusesFilesThatCannotBoot()
    {
        EspFlasher.CheckImage(Image());
        var appOnly = Image();
        appOnly[0x8000] = 0;
        var otherChip = Image();
        otherChip[12] = 5;
        foreach (var bad in new[] { appOnly, otherChip, [], new byte[100_000] })
            Assert.Throws<FlashException>(() => EspFlasher.CheckImage(bad));
    }

    /// <summary>Les fichiers réels du projet, s'ils sont présents sur cet ordinateur.</summary>
    [Fact]
    public void AcceptsRealImages()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "platformio.ini"))) root = root.Parent;
        if (root is null) return;
        var build = Path.Combine(root.FullName, ".pio", "build", "esp32-4848s040");
        var full = Path.Combine(build, "firmware.factory.bin");
        if (!File.Exists(full)) return;
        EspFlasher.CheckImage(File.ReadAllBytes(full));
        Assert.Throws<FlashException>(() => EspFlasher.CheckImage(File.ReadAllBytes(Path.Combine(build, "firmware.bin"))));
    }

    private sealed class Immediate(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
