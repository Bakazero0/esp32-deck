using System.Net.Http.Json;
using System.Text.Json;
using EspDeck.Core.Protocol;

namespace EspDeck.Core.Updates;

/// <summary>Firmware publié, décrit par firmware.json (écrit par tools/release.py).</summary>
public sealed record FirmwareRelease(string Version, string Board, int Proto, string File, int Size, string Sha256, FirmwareFile? Full = null);

/// <summary>Image de toute la flash (amorçage, partitions, firmware), pour une carte qui n'est pas encore un deck.</summary>
public sealed record FirmwareFile(string File, int Size, string Sha256);

/// <summary>Cherche et télécharge le firmware publié avec la dernière version.</summary>
public sealed class FirmwareFeed(HttpClient http, Uri baseUrl)
{
    private const string ManifestName = "firmware.json";
    private const int MaxSize = 4 * 1024 * 1024; // une partition de l'appareil (3 Mo) et ce qui la précède

    public async Task<FirmwareRelease> GetLatestAsync(CancellationToken ct = default)
    {
        var release = await http.GetFromJsonAsync<FirmwareRelease>(new Uri(baseUrl, ManifestName), JsonSerializerOptions.Web, ct);
        if (release is not { Version: not null, Board: not null } || !IsValid(new FirmwareFile(release.File, release.Size, release.Sha256)))
            throw new InvalidDataException($"{ManifestName} incomplet ou invalide");
        return release;
    }

    /// <summary>Télécharge le firmware et vérifie sa taille et son empreinte.</summary>
    public Task<byte[]> DownloadAsync(FirmwareRelease release, CancellationToken ct = default) =>
        DownloadAsync(new FirmwareFile(release.File, release.Size, release.Sha256), ct);

    public async Task<byte[]> DownloadAsync(FirmwareFile file, CancellationToken ct = default)
    {
        if (!IsValid(file)) throw new InvalidDataException($"{ManifestName} incomplet ou invalide");
        var image = await http.GetByteArrayAsync(new Uri(baseUrl, Uri.EscapeDataString(file.File)), ct);
        if (image.Length != file.Size || !DeckClient.Sha256Hex(image).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("le firmware téléchargé est incomplet ou altéré");
        return image;
    }

    private static bool IsValid(FirmwareFile file) =>
        file is { File: not null, Sha256: not null, Size: > 0 and <= MaxSize } && Path.GetFileName(file.File) == file.File;

    /// <summary>Compare deux versions « 1.2.3 » ; à numéro égal, une version suffixée (« 1.2.3-test ») est plus ancienne.</summary>
    public static bool IsNewer(string candidate, string installed)
    {
        var (newer, newerSuffix) = Parse(candidate);
        var (current, currentSuffix) = Parse(installed);
        if (newer is null || current is null) return false;
        return newer > current || (newer == current && currentSuffix && !newerSuffix);
    }

    private static (Version?, bool HasSuffix) Parse(string text)
    {
        int dash = text.IndexOf('-');
        return (Version.TryParse(dash < 0 ? text : text[..dash], out var version) ? version : null, dash >= 0);
    }
}
