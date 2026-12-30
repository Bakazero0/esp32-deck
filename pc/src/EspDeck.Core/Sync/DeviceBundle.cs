using System.Text.Json;
using System.Text.Json.Serialization;
using EspDeck.Core.Icons;
using EspDeck.Core.Profiles;
using EspDeck.Core.Protocol;

namespace EspDeck.Core.Sync;

/// <summary>
/// Fichiers à envoyer à l'appareil pour un profil : /config.json (affichage et navigation
/// seulement) et les icônes, nommées d'après leur contenu.
/// </summary>
public sealed class DeviceBundle
{
    public const string ConfigPath = "/config.json";
    public const string IconDir = "/icons";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public IReadOnlyDictionary<string, byte[]> Files { get; }
    public byte[] Config => Files[ConfigPath];
    public string ConfigSha256 { get; }

    /// <summary>Icône barrée de chaque touche qui coupe une source, affichée en retour d'état.</summary>
    public IReadOnlyDictionary<string, string> MutedIcons { get; }

    /// <summary>Icônes illisibles ou inconnues, ignorées (la touche s'affiche sans icône).</summary>
    public IReadOnlyList<string> Warnings { get; }

    private DeviceBundle(Dictionary<string, byte[]> files, Dictionary<string, string> mutedIcons, List<string> warnings)
    {
        Files = files;
        MutedIcons = mutedIcons;
        Warnings = warnings;
        ConfigSha256 = DeckClient.Sha256Hex(files[ConfigPath]);
    }

    public static DeviceBundle Build(Profile profile)
    {
        var files = new Dictionary<string, byte[]>();
        var warnings = new List<string>();
        int iconSize = IconRenderer.SizeForGrid(profile.Columns);
        int slots = profile.Columns * profile.Rows;

        string? IconFile(string? iconRef, string? color)
        {
            if (string.IsNullOrWhiteSpace(iconRef)) return null;
            try
            {
                var data = IconRenderer.RenderDki(iconRef, iconSize, color);
                var path = $"{IconDir}/{DeckClient.Sha256Hex(data)[..16]}.bin";
                files[path] = data;
                return path;
            }
            catch (Exception e) when (e is ArgumentException or IOException or InvalidDataException)
            {
                warnings.Add($"icône « {iconRef} » : {e.Message}");
                return null;
            }
        }

        var config = new DeviceConfig(
            Version: 1,
            Grid: profile.Columns == 3 ? "3x3" : "4x3",
            Brightness: Math.Clamp(profile.Brightness, 5, 100),
            StartPage: profile.StartPage,
            Pages: profile.Pages.Select(page => new DevicePage(
                page.Id, page.Name, string.IsNullOrEmpty(page.Parent) ? null : page.Parent,
                page.Buttons
                    .Where(b => page.HasButtons && b.Pos >= 0 && b.Pos < slots)
                    .OrderBy(b => b.Pos)
                    .Select(b => new DeviceButton(b.Pos, b.Id, b.Label, IconFile(b.Icon, b.IconColor),
                        string.IsNullOrEmpty(b.Nav) ? null : b.Nav))
                    .ToList(),
                page.Stats?.Take(StatsBoard.MaxStats).Select(id => new DeviceStat(id, StatsBoard.NameOf(id))).ToList(),
                page.IsWeb ? true : null))
                .ToList());

        files[ConfigPath] = JsonSerializer.SerializeToUtf8Bytes(config, Json);

        var mutedIcons = new Dictionary<string, string>();
        foreach (var button in profile.Pages.SelectMany(p => p.Buttons))
            if (IconFile(ButtonLooks.MutedIcon(button), null) is { } path) mutedIcons[button.Id] = path;

        return new DeviceBundle(files, mutedIcons, warnings);
    }

    private sealed record DeviceConfig(int Version, string Grid, int Brightness, string StartPage, List<DevicePage> Pages);

    /// <param name="Web">Page web : l'appareil affiche les images envoyées par le PC (absent pour les autres pages).</param>
    private sealed record DevicePage(string Id, string Name, string? Parent, List<DeviceButton> Buttons, List<DeviceStat>? Stats, bool? Web);

    private sealed record DeviceStat(string Id, string Name);

    private sealed record DeviceButton(int Pos, string Id, string Label, string? Icon, string? Nav);
}
