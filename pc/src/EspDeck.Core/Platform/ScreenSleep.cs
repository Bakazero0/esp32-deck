namespace EspDeck.Core.Platform;

/// <summary>Ce que montre l'écran en veille.</summary>
public enum SleepMode { Off, Dim, Clock }

/// <summary>Quand l'écran de l'appareil se met en veille, et ce qu'il montre alors.</summary>
/// <param name="OnLock">Quand la session Windows est verrouillée.</param>
/// <param name="IdleMinutes">Sans clavier, souris ni touche du deck depuis ce temps ; 0 = jamais.</param>
public sealed record SleepSettings(bool OnLock = true, int IdleMinutes = 0, SleepMode Mode = SleepMode.Off)
{
    public static readonly int[] IdleChoices = [0, 5, 10, 15, 30, 60];

    public const int DimLevel = 10;
    public const int ClockLevel = 15;

    /// <summary>Luminosité de l'écran en veille, en %.</summary>
    public static int LevelOf(SleepMode mode) => mode switch
    {
        SleepMode.Dim => DimLevel,
        SleepMode.Clock => ClockLevel,
        _ => 0,
    };

    public bool Enabled => OnLock || IdleMinutes > 0;

    public string Summary => !Enabled ? "Jamais"
        : (OnLock, IdleMinutes) switch
        {
            (true, 0) => "PC verrouillé",
            (false, var m) => $"Après {m} min",
            (true, var m) => $"Verrouillé ou {m} min",
        };
}

/// <param name="Locked">Session verrouillée (écran de connexion de Windows).</param>
/// <param name="Idle">Temps depuis le dernier appui sur le clavier ou la souris de l'ordinateur.</param>
public readonly record struct SessionActivity(bool Locked, TimeSpan Idle);

/// <summary>État de la session de l'ordinateur ; null si inconnu sur ce système.</summary>
public interface ISessionWatcher
{
    SessionActivity Read();
}

/// <summary>
/// Décide si l'écran de l'appareil doit dormir. Une touche du deck compte comme une activité :
/// elle réveille l'écran, même quand le PC est verrouillé (pendant <see cref="WakeTime"/>).
/// </summary>
public sealed class ScreenSleep(ISessionWatcher? session, Func<DateTime>? clock = null)
{
    /// <summary>Durée pendant laquelle l'écran reste allumé après une touche, PC verrouillé.</summary>
    public static readonly TimeSpan WakeTime = TimeSpan.FromSeconds(30);

    private readonly Func<DateTime> _clock = clock ?? (() => DateTime.UtcNow);
    private DateTime _lastTouch = DateTime.MinValue;

    public SleepSettings Settings { get; set; } = new();

    /// <summary>Une touche ou une page a été touchée sur l'appareil.</summary>
    public void Touched() => _lastTouch = _clock();

    public bool ShouldSleep()
    {
        var settings = Settings;
        if (session is null || !settings.Enabled) return false;
        SessionActivity activity;
        try
        {
            activity = session.Read();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        var sinceTouch = _clock() - _lastTouch;
        if (settings.OnLock && activity.Locked && sinceTouch >= WakeTime) return true;
        if (settings.IdleMinutes <= 0) return false;
        var idle = activity.Idle < sinceTouch ? activity.Idle : sinceTouch;
        return idle >= TimeSpan.FromMinutes(settings.IdleMinutes);
    }
}
