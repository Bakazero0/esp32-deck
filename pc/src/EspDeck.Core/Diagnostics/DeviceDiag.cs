using System.Text.Json;

namespace EspDeck.Core.Diagnostics;

/// <summary>Réponse du firmware à DIAG, mise en phrases, avec les anomalies repérées.</summary>
public sealed class DeviceDiag
{
    public IReadOnlyList<string> Lines { get; }
    public IReadOnlyList<string> Problems { get; }
    public IReadOnlyList<string> Logs { get; }

    private DeviceDiag(List<string> lines, List<string> problems, List<string> logs) =>
        (Lines, Problems, Logs) = (lines, problems, logs);

    private static string Mo(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024:0.#} Mo" : $"{bytes / 1024} Ko";

    private static readonly Dictionary<string, string> Resets = new()
    {
        ["poweron"] = "mise sous tension",
        ["external"] = "bouton de redémarrage",
        ["software"] = "redémarrage demandé (mise à jour…)",
        ["panic"] = "plantage du firmware",
        ["int_watchdog"] = "blocage (chien de garde)",
        ["task_watchdog"] = "blocage (chien de garde)",
        ["watchdog"] = "blocage (chien de garde)",
        ["brownout"] = "chute de tension : alimentation ou câble trop faible",
        ["usb"] = "port USB",
    };

    public static DeviceDiag Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var lines = new List<string>();
        var problems = new List<string>();

        long Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
        string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        JsonElement Obj(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

        var chip = Obj("chip");
        if (chip.ValueKind == JsonValueKind.Object)
            lines.Add($"Puce : {Str(chip, "model")} révision {Num(chip, "rev")}, {Num(chip, "cores")} cœurs à {Num(chip, "mhz")} MHz (SDK {Str(chip, "sdk")})");

        var mem = Obj("mem");
        if (mem.ValueKind == JsonValueKind.Object)
        {
            long flash = Num(mem, "flash"), psram = Num(mem, "psram");
            lines.Add($"Mémoire : flash {Mo(flash)}, PSRAM {Mo(psram)} (libre {Mo(Num(mem, "psramFree"))}), " +
                      $"RAM libre {Mo(Num(mem, "heapFree"))} (minimum {Mo(Num(mem, "heapMin"))}, plus grand bloc {Mo(Num(mem, "heapMaxBlock"))})");
            if (flash != 16 * 1024 * 1024) problems.Add($"flash de {Mo(flash)} au lieu de 16 Mo : autre modèle de carte");
            // Une PSRAM de 8 Mo se présente avec environ 7,3 Mo utilisables
            if (psram < 6 * 1024 * 1024) problems.Add($"PSRAM de {Mo(psram)} au lieu de 8 Mo : autre modèle de carte, ou PSRAM non détectée");
        }

        var reset = Str(root, "reset");
        lines.Add($"Dernier démarrage : {Resets.GetValueOrDefault(reset, reset)}, il y a {TimeSpan.FromSeconds(Num(root, "uptime")):h\\:mm\\:ss}");
        if (reset is "panic" or "int_watchdog" or "task_watchdog" or "watchdog") problems.Add($"le firmware a redémarré après un {Resets[reset]}");
        if (reset == "brownout") problems.Add("chute de tension au démarrage : essayer un autre câble ou un autre port USB");

        bool display = Bool(root, "display");
        lines.Add($"Écran : {(display ? "initialisé" : "échec de l'initialisation")} (réglages {Str(root, "panel")})");
        if (!display) problems.Add("l'écran ne s'est pas initialisé");

        var touch = Obj("touch");
        if (touch.ValueKind == JsonValueKind.Object)
        {
            long addr = Num(touch, "addr");
            if (addr == 0)
            {
                lines.Add("Tactile : aucune puce GT911 trouvée");
                problems.Add("tactile introuvable : autre puce tactile, ou mauvais branchement");
            }
            else
            {
                long xMax = Num(touch, "xMax"), yMax = Num(touch, "yMax");
                lines.Add($"Tactile : GT911 à l'adresse 0x{addr:X2}, identifiant « {Str(touch, "id").TrimEnd('?')} », résolution déclarée {xMax}×{yMax}, " +
                          $"{Num(touch, "touches")} appui(s), {Num(touch, "errors")} lecture(s) ratée(s)");
                // La résolution réglée dans la puce n'est pas fiable (1024×600 sur des cartes qui marchent) : le test des cibles fait foi
                if (Num(touch, "errors") > 10) problems.Add("lectures du tactile qui échouent souvent");
            }
        }

        var fs = Obj("fs");
        if (fs.ValueKind == JsonValueKind.Object)
        {
            lines.Add($"Stockage : {(Bool(fs, "ok") ? "monté" : "échec")}, {Mo(Num(fs, "free"))} libres");
            if (!Bool(fs, "ok")) problems.Add("le stockage interne (LittleFS) ne s'est pas monté");
        }

        var ota = Obj("ota");
        if (ota.ValueKind == JsonValueKind.Object)
            lines.Add($"Partition : {Str(ota, "partition")}{(Bool(ota, "pending") ? " (version pas encore validée)" : "")}");

        var logs = root.TryGetProperty("logs", out var l) && l.ValueKind == JsonValueKind.Array
            ? l.EnumerateArray().Select(e => e.GetString() ?? "").ToList() : [];
        return new DeviceDiag(lines, problems, logs);
    }
}
