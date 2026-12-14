using Velopack;
using Velopack.Sources;

namespace EspDeck.App;

/// <summary>Mise à jour de l'application elle-même.</summary>
public interface IAppUpdater
{
    /// <summary>Version disponible, ou null si l'application est à jour.</summary>
    Task<string?> CheckAsync();

    Task DownloadAsync(Action<int> progress);

    /// <summary>Installe la version téléchargée dès que l'application sera fermée, puis la relance.</summary>
    void ApplyAfterExit();
}

/// <summary>Versions publiées sur GitHub, installées par Velopack.</summary>
public sealed class VelopackUpdater : IAppUpdater
{
    private readonly UpdateManager _manager;
    private UpdateInfo? _update;

    private VelopackUpdater(UpdateManager manager) => _manager = manager;

    /// <summary>Null si l'application n'a pas été installée (lancée depuis les sources).</summary>
    public static VelopackUpdater? TryCreate()
    {
        IUpdateSource source = UpdateAddresses.Override is { } test
            ? new SimpleWebSource(test)
            : new GithubSource(UpdateAddresses.Repository, null, prerelease: false);
        var manager = new UpdateManager(source);
        return manager.IsInstalled ? new VelopackUpdater(manager) : null;
    }

    public async Task<string?> CheckAsync()
    {
        _update = await _manager.CheckForUpdatesAsync();
        return _update?.TargetFullRelease.Version.ToString();
    }

    public Task DownloadAsync(Action<int> progress) => _manager.DownloadUpdatesAsync(Found, progress);

    public void ApplyAfterExit() => _manager.WaitExitThenApplyUpdates(Found.TargetFullRelease, silent: false, restart: true);

    private UpdateInfo Found => _update ?? throw new InvalidOperationException("aucune mise à jour trouvée");
}

internal static class UpdateAddresses
{
    public const string Repository = "https://github.com/Bakazero0/esp32-deck";

    /// <summary>Adresse de remplacement (terminée par /), pour essayer une version avant de la publier.</summary>
    public static Uri? Override { get; } =
        Uri.TryCreate(Environment.GetEnvironmentVariable("ESPDECK_UPDATE_URL"), UriKind.Absolute, out var uri) ? uri : null;

    /// <summary>Fichiers de la dernière version publiée. Cette adresse n'est pas soumise aux limites de l'API de GitHub.</summary>
    public static Uri Files { get; } = Override ?? new Uri(Repository + "/releases/latest/download/");
}
