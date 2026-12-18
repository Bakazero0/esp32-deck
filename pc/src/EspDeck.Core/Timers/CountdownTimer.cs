using System.Text;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Timers;

/// <summary>Réglages du minuteur, propres à cet ordinateur.</summary>
/// <param name="Format">Ex. "hh:mm:ss" ; voir <see cref="CountdownTimer.Format"/>.</param>
/// <param name="EndText">Texte écrit quand le temps est écoulé ; vide : le temps à zéro.</param>
/// <param name="AutoStart">Ajouter ou régler du temps démarre le minuteur s'il est arrêté.</param>
public sealed record TimerSettings(string Format = TimerSettings.DefaultFormat, string EndText = "", bool AutoStart = true)
{
    public const string DefaultFormat = "hh:mm:ss";
}

/// <param name="Finished">Arrivé à zéro tout seul (et pas remis à zéro depuis).</param>
public sealed record TimerState(TimeSpan Remaining, bool Running, bool Finished)
{
    public bool IsIdle => !Running && !Finished && Remaining == TimeSpan.Zero;
}

/// <summary>
/// Compte à rebours piloté par les touches. Son texte est écrit dans un fichier qu'OBS affiche
/// (source « Texte (GDI+) », lecture depuis un fichier).
/// </summary>
public sealed class CountdownTimer(Func<DateTime>? clock = null)
{
    public static readonly TimeSpan Max = TimeSpan.FromHours(99) + TimeSpan.FromMinutes(59) + TimeSpan.FromSeconds(59);

    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private readonly object _lock = new();
    private TimeSpan _remaining; // à l'arrêt
    private DateTime? _endsAt;   // en marche
    private bool _finished;

    public TimerSettings Settings { get; set; } = new();

    public event Action? Changed;

    public TimerState State
    {
        get
        {
            lock (_lock)
            {
                Tick();
                return new TimerState(Remaining(), _endsAt is not null, _finished);
            }
        }
    }

    /// <summary>Texte à afficher dans OBS.</summary>
    public string Text
    {
        get
        {
            var state = State;
            return state.Finished && Settings.EndText.Length > 0 ? Settings.EndText : Format(state.Remaining, Settings.Format);
        }
    }

    public void Run(TimerAction action)
    {
        var amount = TimeSpan.FromMinutes(Math.Clamp(action.Minutes, 0, TimerAction.MaxMinutes));
        lock (_lock)
        {
            Tick();
            switch (action.Command)
            {
                case TimerCommand.Add:
                    SetRemaining(Left() + amount, start: Settings.AutoStart);
                    break;
                case TimerCommand.Subtract:
                    var left = Left() - amount;
                    if (left <= TimeSpan.Zero) Stop(TimeSpan.Zero);
                    else SetRemaining(left, start: false);
                    break;
                case TimerCommand.Set:
                    SetRemaining(amount, start: Settings.AutoStart);
                    break;
                case TimerCommand.StartPause:
                    if (_endsAt is not null) Stop(Left());
                    else if (_remaining > TimeSpan.Zero) SetRemaining(_remaining, start: true);
                    break;
                case TimerCommand.Reset:
                    Stop(TimeSpan.Zero);
                    break;
            }
        }
        Changed?.Invoke();
    }

    private TimeSpan Left() => _endsAt is { } end ? end - _now() : _remaining;

    private TimeSpan Remaining()
    {
        var left = Left();
        // Arrondi à la seconde supérieure : 4,2 s restantes s'affichent 00:05, comme un minuteur de cuisine
        return left <= TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Ceiling(left.TotalSeconds - 0.001));
    }

    private void SetRemaining(TimeSpan time, bool start)
    {
        if (time > Max) time = Max;
        _finished = false;
        if (time <= TimeSpan.Zero) { Stop(TimeSpan.Zero); return; }
        if (_endsAt is not null || start) _endsAt = _now() + time;
        else _remaining = time;
    }

    private void Stop(TimeSpan remaining)
    {
        _endsAt = null;
        _remaining = remaining;
        _finished = false;
    }

    // Arrivée à zéro : le minuteur s'arrête et le signale
    private void Tick()
    {
        if (_endsAt is { } end && end <= _now())
        {
            _endsAt = null;
            _remaining = TimeSpan.Zero;
            _finished = true;
        }
    }

    /// <summary>
    /// Met en forme une durée. hh, mm, ss : sur deux chiffres ; h, m, s : sans zéro devant.
    /// Sans heures dans le format, les minutes dépassent 59 (90:00). Le texte entre guillemets est recopié tel quel.
    /// </summary>
    public static string Format(TimeSpan time, string format)
    {
        if (string.IsNullOrWhiteSpace(format)) format = TimerSettings.DefaultFormat;
        bool hasHours = HasToken(format, 'h');
        bool hasMinutes = HasToken(format, 'm');
        long totalSeconds = (long)time.TotalSeconds;
        long hours = hasHours ? totalSeconds / 3600 : 0;
        long minutes = hasMinutes ? (totalSeconds - hours * 3600) / 60 : 0;
        long seconds = totalSeconds - hours * 3600 - minutes * 60;
        if (!hasHours && !hasMinutes) seconds = totalSeconds;

        var text = new StringBuilder();
        for (int i = 0; i < format.Length; i++)
        {
            char c = format[i];
            if (c == '"')
            {
                int close = format.IndexOf('"', i + 1);
                if (close < 0) close = format.Length;
                text.Append(format, i + 1, close - i - 1);
                i = close;
                continue;
            }
            if (c is not ('h' or 'm' or 's'))
            {
                text.Append(c);
                continue;
            }
            bool two = i + 1 < format.Length && format[i + 1] == c;
            if (two) i++;
            long value = c switch { 'h' => hours, 'm' => minutes, _ => seconds };
            text.Append(two ? value.ToString("00") : value.ToString());
        }
        return text.ToString();
    }

    // Lettre présente hors du texte entre guillemets
    private static bool HasToken(string format, char letter)
    {
        bool quoted = false;
        foreach (char c in format)
        {
            if (c == '"') quoted = !quoted;
            else if (c == letter && !quoted) return true;
        }
        return false;
    }
}

/// <summary>Écrit le texte du minuteur dans un fichier, seulement quand il change.</summary>
public sealed class TimerFile(CountdownTimer timer, string path)
{
    private string? _written;

    public string Path { get; } = path;

    /// <returns>Le texte en place. Une erreur d'écriture (fichier ouvert ailleurs…) est réessayée au tour suivant.</returns>
    public string Update()
    {
        var text = timer.Text;
        if (text == _written) return text;
        try
        {
            // OBS lit l'UTF-8 ; on remplace d'un coup pour qu'il ne voie jamais un fichier à moitié écrit
            var tmp = Path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, Path, overwrite: true);
            _written = text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // réessayé au prochain tour
        }
        return text;
    }
}
