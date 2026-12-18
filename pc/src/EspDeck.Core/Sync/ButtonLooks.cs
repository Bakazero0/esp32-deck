using EspDeck.Core.Icons;
using EspDeck.Core.Obs;
using EspDeck.Core.Profiles;
using EspDeck.Core.Timers;

namespace EspDeck.Core.Sync;

/// <summary>Apparence temporaire d'une touche selon l'état réel ("accent" : bleu, "alert" : rouge).</summary>
public sealed record ButtonLook(string Style, string? Label = null, bool MutedIcon = false);

/// <summary>Retours d'état : ce que l'appareil doit montrer selon l'état d'OBS et du minuteur.</summary>
public static class ButtonLooks
{
    public static Dictionary<string, ButtonLook> Compute(Profile profile, ObsState obs, DateTime now, TimerState? timer = null)
    {
        var looks = new Dictionary<string, ButtonLook>();
        foreach (var button in profile.Pages.SelectMany(p => p.Buttons))
        {
            var look = button.Action switch
            {
                ObsAction action when obs.IsConnected => Look(action, obs, now),
                TimerAction { Command: TimerCommand.StartPause } when timer is not null => Look(timer),
                _ => null,
            };
            if (look is not null) looks[button.Id] = look;
        }
        return looks;
    }

    /// <summary>La touche marche / pause montre le temps restant : rouge quand il défile, bleue en pause.</summary>
    private static ButtonLook? Look(TimerState timer) => timer switch
    {
        { Running: true } => new("alert", Format(timer.Remaining)),
        { Finished: true } => new("alert", Format(TimeSpan.Zero)),
        { IsIdle: false } => new("accent", Format(timer.Remaining)),
        _ => null,
    };

    private static ButtonLook? Look(ObsAction action, ObsState obs, DateTime now) => action.Command switch
    {
        ObsCommand.Scene when action.Target == obs.CurrentScene => new("accent"),
        ObsCommand.Mute when action.Target is not null && obs.Muted.Contains(action.Target) => new("alert", MutedIcon: true),
        ObsCommand.Record when obs.Record.Active => new(obs.Record.Paused ? "accent" : "alert", Format(obs.Record.Elapsed(now))),
        ObsCommand.RecordPause when obs.Record.Paused => new("accent"),
        ObsCommand.Stream when obs.Stream.Active => new("alert", Format(obs.Stream.Elapsed(now))),
        ObsCommand.VirtualCam when obs.VirtualCam => new("accent"),
        _ => null,
    };

    internal static string Format(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : time.ToString(@"mm\:ss");

    /// <summary>Icône barrée à montrer quand la source est coupée, ou null s'il n'y en a pas pour cette icône.</summary>
    public static string? MutedIcon(ButtonDef button) => button switch
    {
        { Action: ObsAction { Command: ObsCommand.Mute }, Icon: "builtin:mic" } => IconRenderer.BuiltinPrefix + "mic-off",
        { Action: ObsAction { Command: ObsCommand.Mute }, Icon: "builtin:volume-up" or "builtin:volume-down" } =>
            IconRenderer.BuiltinPrefix + "volume-mute",
        _ => null,
    };
}
