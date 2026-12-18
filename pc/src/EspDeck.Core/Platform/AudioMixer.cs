using EspDeck.Core.Profiles;

namespace EspDeck.Core.Platform;

/// <summary>Application qui a du son ouvert. <paramref name="Name"/> : nom du programme (« Discord »), sans « .exe ».</summary>
/// <param name="Title">Nom lisible (« OBS Studio » pour obs64).</param>
/// <param name="Volume">De 0 à 100.</param>
public sealed record AudioApp(string Name, string Title, int Volume, bool Muted);

/// <summary>Volume de chaque application, propre à chaque système d'exploitation.</summary>
public interface IAudioMixer
{
    /// <summary>Applications qui ont du son ouvert, une seule fois chacune même avec plusieurs processus.</summary>
    IReadOnlyList<AudioApp> Apps();

    /// <summary>Applique la commande à tous les sons de l'application. Null si elle n'en a aucun.</summary>
    AudioApp? Change(AppVolumeAction action);
}

/// <summary>Garde les derniers niveaux connus, pour les afficher sur les touches sans interroger le système à chaque fois.</summary>
public sealed class AudioLevels(IAudioMixer mixer) : IAudioMixer
{
    private volatile IReadOnlyDictionary<string, AudioApp> _levels = new Dictionary<string, AudioApp>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, AudioApp> Levels => _levels;

    public IReadOnlyList<AudioApp> Apps()
    {
        var apps = mixer.Apps();
        _levels = apps.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        return apps;
    }

    public AudioApp? Change(AppVolumeAction action)
    {
        var app = mixer.Change(action);
        if (app is not null)
            _levels = new Dictionary<string, AudioApp>(_levels, StringComparer.OrdinalIgnoreCase) { [app.Name] = app };
        return app;
    }

    /// <summary>Nouveau volume après la commande, de 0 à 100.</summary>
    public static int Apply(AppVolumeAction action, int volume) => action.Command switch
    {
        VolumeCommand.Up => Math.Min(100, volume + action.Step),
        VolumeCommand.Down => Math.Max(0, volume - action.Step),
        _ => volume,
    };
}
