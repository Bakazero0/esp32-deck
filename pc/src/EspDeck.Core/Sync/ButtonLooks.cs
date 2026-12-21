using EspDeck.Core.Icons;
using EspDeck.Core.Obs;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;
using EspDeck.Core.Timers;

namespace EspDeck.Core.Sync;

/// <summary>Apparence temporaire d'une touche selon l'état réel ("accent" : bleu, "alert" : rouge).</summary>
public sealed record ButtonLook(string Style, string? Label = null, bool MutedIcon = false);

/// <summary>Retours d'état : ce que l'appareil doit montrer selon l'état d'OBS et du minuteur.</summary>
public static class ButtonLooks
{
    public static Dictionary<string, ButtonLook> Compute(Profile profile, ObsState obs, DateTime now, TimerState? timer = null,
        IReadOnlyDictionary<string, AudioApp>? volumes = null, NowPlaying? playing = null)
    {
        var looks = new Dictionary<string, ButtonLook>();
        foreach (var button in profile.Pages.SelectMany(p => p.Buttons))
        {
            var look = button.Action switch
            {
                ObsAction action when obs.IsConnected => Look(action, obs, now),
                TimerAction { Command: TimerCommand.StartPause } when timer is not null => Look(timer),
                AppVolumeAction a when volumes?.GetValueOrDefault(a.App.Trim()) is { } app => Look(button.Label, app),
                MediaAction { Command: MediaCommand.PlayPause } when playing is not null => Look(playing),
                _ => null,
            };
            if (look is not null) looks[button.Id] = look;
        }
        return looks;
    }

    /// <summary>Plus de caractères ne tiennent pas sur une ligne de touche.</summary>
    private const int MaxLabel = 12;

    /// <summary>Niveau de l'application à côté du nom de la touche s'il tient, sinon seul ; rouge si le son est coupé.</summary>
    private static ButtonLook Look(string label, AudioApp app)
    {
        var value = app.Muted ? "muet" : $"{app.Volume}%";
        var text = label.Length + 1 + value.Length <= MaxLabel ? $"{label} {value}" : app.Muted ? "Muet" : $"{app.Volume} %";
        return new(app.Muted ? "alert" : "normal", text, MutedIcon: app.Muted);
    }

    /// <summary>La touche lecture / pause montre le titre en cours, en bleu pendant la lecture.</summary>
    /// <remarks>Un titre que l'appareil ne sait pas écrire (autre alphabet) laisse la place à l'artiste, sinon au libellé.</remarks>
    private static ButtonLook Look(NowPlaying playing)
    {
        var text = DeviceText.Clean(playing.Title) is { Length: > 0 } title ? title : DeviceText.Clean(playing.Artist);
        return new(playing.Playing ? "accent" : "normal", text.Length > 0 ? Shorten(text) : null);
    }

    /// <summary>Coupe un texte trop long pour une touche, avec des points de suspension.</summary>
    public static string Shorten(string text)
    {
        text = text.Trim();
        return text.Length <= MaxLabel ? text : text[..(MaxLabel - 1)].TrimEnd() + "…";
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
        { Action: ObsAction { Command: ObsCommand.Mute } or AppVolumeAction, Icon: "builtin:volume-up" or "builtin:volume-down" } =>
            IconRenderer.BuiltinPrefix + "volume-mute",
        { Action: AppVolumeAction, Icon: "builtin:mic" } => IconRenderer.BuiltinPrefix + "mic-off",
        _ => null,
    };
}
