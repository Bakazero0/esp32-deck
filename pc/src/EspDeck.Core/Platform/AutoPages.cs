using EspDeck.Core.Profiles;

namespace EspDeck.Core.Platform;

/// <param name="Name">Nom du processus, sans ".exe" (ce que retient le profil).</param>
/// <param name="Title">Nom lisible (description du programme), ou le nom du processus.</param>
public sealed record RunningApp(string Name, string Title);

/// <summary>Programmes qui ont une fenêtre ouverte, et celui qui est au premier plan.</summary>
public interface IForegroundApps
{
    /// <summary>Null si aucun programme n'est au premier plan (bureau verrouillé, changement de fenêtre…).</summary>
    string? Foreground();

    IReadOnlyList<RunningApp> Running();
}

/// <summary>
/// Affiche sur l'appareil la page liée au programme au premier plan, puis revient à la page d'avant quand on le
/// quitte. Changer de page à la main sur l'appareil annule ce retour.
/// </summary>
public sealed class AutoPages(IForegroundApps? apps, Func<DateTime>? clock = null)
{
    /// <summary>Un programme doit rester au premier plan ce temps-là : passer d'une fenêtre à l'autre ne change rien.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(600);

    // Fenêtres qui passent au premier plan sans qu'on quitte vraiment le programme en cours
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "EspDeck", "LockApp", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp",
        "TextInputHost", "ShellHost", "SnippingTool", "ScreenClippingHost",
    };

    private readonly Func<DateTime> _clock = clock ?? (() => DateTime.UtcNow);
    private readonly object _lock = new();
    private string? _candidate;
    private DateTime _candidateSince;
    private string? _app;         // programme pris en compte en dernier
    private string? _appPage;     // page liée à ce programme à ce moment-là (le profil peut changer)
    private string? _devicePage;  // page affichée sur l'appareil, si on la connaît
    private string? _autoPage;    // page ouverte automatiquement
    private string? _returnPage;  // page à remettre en quittant le programme

    /// <summary>L'appareil affiche sa page de départ (connexion, nouvelle configuration).</summary>
    public void Reset(string? page)
    {
        lock (_lock)
        {
            _devicePage = page;
            _autoPage = _returnPage = null;
            _app = _appPage = null; // le programme au premier plan sera pris en compte à nouveau
        }
    }

    /// <summary>On a changé de page sur l'appareil.</summary>
    public void DevicePage(string page)
    {
        lock (_lock)
        {
            _devicePage = page;
            if (page != _autoPage) _autoPage = _returnPage = null;
        }
    }

    /// <summary>Page à afficher maintenant sur l'appareil, ou null pour ne rien changer.</summary>
    public string? Update(Profile profile)
    {
        if (apps is null) return null;
        string? app;
        try
        {
            app = apps.Foreground();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or DllNotFoundException)
        {
            return null;
        }
        return Decide(profile, app);
    }

    /// <summary>Décision, une fois le programme au premier plan connu (séparé pour les tests).</summary>
    public string? Decide(Profile profile, string? app)
    {
        lock (_lock)
        {
            if (app is null || Ignored.Contains(app)) return null;
            var now = _clock();
            if (!string.Equals(app, _candidate, StringComparison.OrdinalIgnoreCase))
            {
                _candidate = app;
                _candidateSince = now;
            }
            if (now - _candidateSince < Settle) return null;
            var target = profile.Pages.FirstOrDefault(p => p.OpensWith(app));
            // Même programme, même page liée : déjà traité. Une page liée entre-temps compte comme un changement
            if (string.Equals(app, _app, StringComparison.OrdinalIgnoreCase) && target?.Id == _appPage) return null;
            _app = app;
            _appPage = target?.Id;

            if (target is not null)
            {
                if (target.Id == _devicePage) return null;
                if (_autoPage is null) _returnPage = _devicePage ?? profile.StartPage;
                _autoPage = _devicePage = target.Id;
                return target.Id;
            }
            if (_autoPage is null) return null;
            var back = profile.FindPage(_returnPage)?.Id ?? profile.StartPage;
            _autoPage = _returnPage = null;
            if (back == _devicePage) return null;
            _devicePage = back;
            return back;
        }
    }
}
