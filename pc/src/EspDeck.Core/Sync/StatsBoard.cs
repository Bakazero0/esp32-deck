using System.Globalization;
using EspDeck.Core.Obs;
using EspDeck.Core.Protocol;
using EspDeck.Core.Twitch;

namespace EspDeck.Core.Sync;

/// <summary>Statistiques de la page dédiée de l'appareil : ce qu'elles s'appellent et ce qu'elles valent.</summary>
public static class StatsBoard
{
    public const int MaxStats = 6; // 2 colonnes × 3 rangées

    public const string StreamTime = "time";
    public const string Bitrate = "bitrate";
    public const string Cpu = "cpu";
    public const string Viewers = "viewers";
    public const string LastFollower = "follower";
    public const string LastSub = "sub";

    public static IReadOnlyList<(string Id, string Name)> All { get; } =
    [
        (StreamTime, "Temps de diffusion"),
        (Bitrate, "Débit"),
        (Cpu, "Processeur (OBS)"),
        (Viewers, "Spectateurs"),
        (LastFollower, "Dernier follow"),
        (LastSub, "Dernier sub"),
    ];

    public static List<string> DefaultIds() => All.Select(s => s.Id).ToList();

    public static string NameOf(string id) => All.FirstOrDefault(s => s.Id == id).Name ?? id;

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>Valeur de chaque statistique, prête à afficher.</summary>
    public static Dictionary<string, StatItem> Compute(ObsState obs, TwitchState twitch, DateTime now)
    {
        var items = new[]
        {
            Item(StreamTime, StreamTimeValue(obs, now)),
            Item(Bitrate, BitrateValue(obs)),
            Item(Cpu, obs.IsConnected && obs.Cpu is { } cpu ? (Number(cpu, "0.0") + "\u00a0%", "normal") : Muted(obs)),
            Item(Viewers, ViewersValue(twitch)),
            Item(LastFollower, twitch.IsLinked ? Name(twitch.LastFollower) : TwitchMissing(twitch)),
            Item(LastSub, LastSubValue(twitch)),
        };
        return items.ToDictionary(i => i.Id);
    }

    private static StatItem Item(string id, (string Value, string Style) v) => new(id, v.Value, v.Style);

    private static (string, string) StreamTimeValue(ObsState obs, DateTime now) =>
        !obs.IsConnected ? Muted(obs)
        : obs.Stream.Active ? (ButtonLooks.Format(obs.Stream.Elapsed(now)), "alert")
        : ("Hors ligne", "muted");

    private static (string, string) BitrateValue(ObsState obs) =>
        !obs.IsConnected ? Muted(obs)
        : !obs.Stream.Active ? ("—", "muted")
        : obs.Kbps is { } kbps ? (Number(kbps, "#,0") + "\u00a0kb/s", "normal")
        : ("…", "muted"); // première mesure dans 2 s

    private static (string, string) ViewersValue(TwitchState twitch) =>
        !twitch.IsLinked ? TwitchMissing(twitch)
        : twitch.Viewers is { } viewers ? (Number(viewers, "#,0"), "normal")
        : ("Hors ligne", "muted");

    private static (string, string) LastSubValue(TwitchState twitch) =>
        !twitch.IsLinked ? TwitchMissing(twitch)
        : twitch.LastSub is not null ? Name(twitch.LastSub)
        : twitch.SubsUnavailable ? ("Non disponible", "muted")
        : ("—", "muted");

    private static (string, string) Muted(ObsState obs) => (obs.Status == ObsStatus.Disabled ? "OBS non relié" : "OBS fermé", "muted");

    private static (string, string) TwitchMissing(TwitchState twitch) =>
        (twitch.Status is TwitchStatus.NotLinked or TwitchStatus.Unavailable ? "Twitch non relié" : "Twitch injoignable", "muted");

    private static (string, string) Name(string? name) => name is null ? ("—", "muted") : (name, "normal");

    // Espace insécable classique : la police de l'appareil n'a pas l'espace fine du français
    private static string Number(double value, string format) =>
        value.ToString(format, French).Replace('\u202f', '\u00a0');
}
