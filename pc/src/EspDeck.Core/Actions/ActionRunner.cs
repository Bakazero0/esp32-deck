using System.Diagnostics;
using System.Text.RegularExpressions;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;
using EspDeck.Core.Timers;

namespace EspDeck.Core.Actions;

/// <summary>Simulation du clavier, propre à chaque système d'exploitation.</summary>
public interface IInputSimulator
{
    void SendHotkey(Hotkey hotkey);
    void SendMedia(MediaCommand command);
}

/// <summary>Gestion des fenêtres, propre à chaque système d'exploitation.</summary>
public interface IWindowActivator
{
    /// <summary>Met au premier plan la fenêtre d'un programme, désigné comme dans <see cref="LaunchAction.Path"/>.</summary>
    /// <returns>False s'il n'a pas de fenêtre ouverte.</returns>
    bool TryActivate(string program);
}

/// <summary>Commandes envoyées à OBS.</summary>
public interface IObsController
{
    Task RunAsync(ObsAction action);
}

/// <summary>Actions sur la chaîne Twitch.</summary>
public interface ITwitchController
{
    Task RunAsync(TwitchAction action);
}

/// <summary>Exécute les actions des touches.</summary>
public sealed partial class ActionRunner(IInputSimulator input, IWindowActivator windows, IObsController? obs = null,
                                         CountdownTimer? timer = null, ITwitchController? twitch = null,
                                         IAudioMixer? mixer = null)
{
    /// <summary>Ajoute "https://" aux adresses saisies sans protocole ("google.com").</summary>
    public static string CompleteUrl(string url)
    {
        url = url.Trim();
        return url.Length == 0 || HasScheme().IsMatch(url) ? url : "https://" + url;
    }

    // "localhost:8080" n'a pas de protocole : après les deux-points, c'est un port
    [GeneratedRegex(@"^[a-z][a-z0-9+.\-]*:(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex HasScheme();

    public async Task RunAsync(DeckAction action)
    {
        switch (action)
        {
            case HotkeyAction a:
                input.SendHotkey(Hotkey.Parse(a.Keys));
                break;
            case MediaAction a:
                input.SendMedia(a.Command);
                break;
            case LaunchAction a:
                var path = Environment.ExpandEnvironmentVariables(a.Path);
                if (a.FocusIfRunning && windows.TryActivate(path)) break;
                Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    Arguments = a.Arguments ?? "",
                    // OBS et d'autres cherchent leurs fichiers dans le dossier courant
                    WorkingDirectory = Path.IsPathFullyQualified(path) ? Path.GetDirectoryName(path) ?? "" : "",
                    UseShellExecute = true,
                })?.Dispose();
                break;
            case OpenUrlAction a:
                Process.Start(new ProcessStartInfo { FileName = CompleteUrl(a.Url), UseShellExecute = true })?.Dispose();
                break;
            case ObsAction a when obs is not null:
                await obs.RunAsync(a);
                break;
            case AppVolumeAction a when mixer is not null:
                if (string.IsNullOrWhiteSpace(a.App)) throw new InvalidOperationException("aucune application choisie");
                if (mixer.Change(a) is null) throw new InvalidOperationException($"« {a.App} » n'a pas de son ouvert (programme fermé ?)");
                break;
            case TwitchAction a when twitch is not null:
                await twitch.RunAsync(a);
                break;
            case TimerAction a when timer is not null:
                timer.Run(a);
                break;
            case DelayAction a:
                await Task.Delay(Math.Clamp(a.Milliseconds, 0, DelayAction.MaxMilliseconds));
                break;
            case MultiAction a:
                for (int i = 0; i < a.Steps.Count; i++)
                {
                    if (a.Steps[i] is MultiAction) throw new NotSupportedException("multi-action dans une multi-action");
                    try
                    {
                        await RunAsync(a.Steps[i]);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        // On s'arrête : la suite dépend souvent de ce qui précède (scène, puis direct…)
                        throw new InvalidOperationException($"étape {i + 1} : {e.Message}", e);
                    }
                }
                break;
            default:
                throw new NotSupportedException($"action non prise en charge : {action.GetType().Name}");
        }
    }
}
