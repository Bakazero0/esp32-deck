using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EspDeck.Core.Protocol;

public sealed record DeckInfo(
    int Proto, string Fw, string Board, int[] Screen, string? Partition, long FsFree, string? ConfigSha256, string[]? Features = null)
{
    /// <summary>Le firmware sait afficher une page de statistiques (0.5.0 et suivants).</summary>
    public bool HasStats => Features?.Contains("stats") == true;

    /// <summary>Le firmware répond au diagnostic (0.6.0 et suivants).</summary>
    public bool HasDiag => Features?.Contains("diag") == true;

    /// <summary>Le firmware sait afficher l'horloge de veille (0.6.0 et suivants).</summary>
    public bool HasClock => Features?.Contains("clock") == true;

    /// <summary>Le firmware affiche les pages web recopiées par le PC (0.7.0 et suivants).</summary>
    public bool HasWeb => Features?.Contains("web") == true;
}

/// <summary>Valeur d'une statistique (SET_STATS). <paramref name="Style"/> : normal, muted, accent ou alert.</summary>
public sealed record StatItem(string Id, string Value, string Style);

public sealed record DeckFile(string Path, long Size);

/// <param name="X">Position touchée, pour la mire de diagnostic ("ev":"diag").</param>
public sealed record ButtonEvent(string Page, string Btn, string Ev, int X = 0, int Y = 0);

/// <summary>Surcharge d'apparence d'une touche (SET_STATE). Les champs null ne sont pas modifiés.</summary>
public sealed record ButtonState(string Btn, string? Style = null, string? Label = null, string? Icon = null, bool? Clear = null);

/// <summary>Commandes de haut niveau du protocole, au-dessus de <see cref="DeckLink"/>.</summary>
public sealed class DeckClient(DeckLink link)
{
    public const int ProtocolVersion = 1;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public DeckLink Link => link;

    public async Task<DeckInfo> HelloAsync(int attempts = 3, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var frame = await link.RequestAsync(FrameType.Hello, ToJson(new { proto = ProtocolVersion }), attempts, timeout, ct);
        if (frame.Type != FrameType.Info) throw new DeckException($"réponse inattendue : {frame.Type}");
        return JsonSerializer.Deserialize<DeckInfo>(frame.Payload, Json)!;
    }

    /// <summary>Ce que le firmware sait de la carte (JSON) ; <paramref name="screen"/> affiche ou retire la mire.</summary>
    public async Task<string> DiagAsync(bool? screen = null, CancellationToken ct = default)
    {
        var frame = await link.RequestAsync(FrameType.Diag, screen is null ? default : ToJson(new { screen }), ct: ct);
        if (frame.Type != FrameType.DiagInfo) ThrowIfError(frame);
        return Encoding.UTF8.GetString(frame.Payload);
    }

    public async Task PingAsync(CancellationToken ct = default)
    {
        var frame = await link.RequestAsync(FrameType.Ping, default, ct: ct);
        if (frame.Type != FrameType.Pong) throw new DeckException($"réponse inattendue : {frame.Type}");
    }

    public async Task<IReadOnlyList<DeckFile>> ListFilesAsync(string dir, CancellationToken ct = default)
    {
        var files = new List<DeckFile>();
        int? offset = 0;
        while (offset is not null)
        {
            var frame = await link.RequestAsync(FrameType.FileList, ToJson(new { dir, offset }), ct: ct);
            if (frame.Type != FrameType.Files) ThrowIfError(frame);
            var page = JsonSerializer.Deserialize<FileListPage>(frame.Payload, Json)!;
            files.AddRange(page.Files);
            offset = page.Next;
        }
        return files;
    }

    public async Task UploadAsync(string path, byte[] data, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        await AckAsync(FrameType.FileBegin, ToJson(new { path, size = data.Length, sha256 = Sha256Hex(data) }), ct);
        await SendChunksAsync(FrameType.FileChunk, data, progress, ct);
        await AckAsync(FrameType.FileEnd, default, ct);
    }

    public Task DeleteFileAsync(string path, CancellationToken ct = default) =>
        AckAsync(FrameType.FileDelete, ToJson(new { path }), ct);

    public Task ReloadAsync(CancellationToken ct = default) => AckAsync(FrameType.Reload, default, ct);

    public Task SetStateAsync(ButtonState state, CancellationToken ct = default) =>
        AckAsync(FrameType.SetState, ToJson(state), ct);

    public Task SetStatsAsync(IEnumerable<StatItem> items, CancellationToken ct = default) =>
        AckAsync(FrameType.SetStats, ToJson(new { items }), ct);

    public Task SetBrightnessAsync(int percent, CancellationToken ct = default) =>
        AckAsync(FrameType.SetBrightness, ToJson(new { value = percent }), ct);

    /// <summary>Horloge plein écran ; sans heure, la retire.</summary>
    public Task SetClockAsync(string? time, string date = "", CancellationToken ct = default) =>
        AckAsync(FrameType.SetClock, time is null ? ToJson(new { show = false }) : ToJson(new { show = true, time, date }), ct);

    public Task ShowPageAsync(string page, CancellationToken ct = default) =>
        AckAsync(FrameType.ShowPage, ToJson(new { page }), ct);

    /// <summary>Envoie un firmware ; l'appareil redémarre dessus après le dernier ACK.</summary>
    public async Task UpdateFirmwareAsync(byte[] image, string version, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        await AckAsync(FrameType.OtaBegin, ToJson(new { size = image.Length, sha256 = Sha256Hex(image), version }), ct);
        try
        {
            await SendChunksAsync(FrameType.OtaChunk, image, progress, ct);
        }
        catch
        {
            try { await AckAsync(FrameType.OtaAbort, default, CancellationToken.None); } catch (DeckException) { }
            throw;
        }
        await AckAsync(FrameType.OtaEnd, default, ct);
    }

    public static string Sha256Hex(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private async Task SendChunksAsync(FrameType type, byte[] data, IProgress<double>? progress, CancellationToken ct)
    {
        var chunk = new byte[FrameCodec.MaxChunk + 4];
        for (int offset = 0; offset < data.Length; offset += FrameCodec.MaxChunk)
        {
            int n = Math.Min(FrameCodec.MaxChunk, data.Length - offset);
            BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)offset);
            Array.Copy(data, offset, chunk, 4, n);
            await AckAsync(type, chunk.AsMemory(0, n + 4), ct);
            progress?.Report((double)(offset + n) / data.Length);
        }
    }

    private async Task AckAsync(FrameType type, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        var frame = await link.RequestAsync(type, payload, ct: ct);
        ThrowIfError(frame);
    }

    private static void ThrowIfError(Frame frame)
    {
        if (frame.Type != FrameType.Ack) throw new DeckException($"réponse inattendue : {frame.Type}");
        var ack = JsonSerializer.Deserialize<AckReply>(frame.Payload, Json)!;
        if (!ack.Ok) throw new DeckException($"refus de l'appareil : {ack.Err}");
    }

    private static byte[] ToJson<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);

    internal static T? FromJson<T>(byte[] payload) => JsonSerializer.Deserialize<T>(payload, Json);

    internal static string Text(byte[] payload) => Encoding.UTF8.GetString(payload);

    private sealed record AckReply(bool Ok, string? Err);

    private sealed record FileListPage(List<DeckFile> Files, int? Next);
}
