using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EspDeck.Core.Diagnostics;
using EspDeck.Core.Obs;
using EspDeck.Core.Platform;
using EspDeck.Core.Timers;
using EspDeck.Core.Twitch;

namespace EspDeck.Core.Profiles;

/// <summary>
/// Réglages propres à cet ordinateur (connexions à OBS et à Twitch), séparés du profil que l'on peut vouloir partager.
/// </summary>
public sealed class SettingsStore(string folder)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly object _lock = new();

    private string FilePath => Path.Combine(folder, "settings.json");

    // Les secrets (mot de passe, jetons) sont chiffrés ; les champs absents des anciens fichiers gardent leur valeur par défaut
    private sealed record Stored(
        bool ObsEnabled = false, string ObsHost = "127.0.0.1", int ObsPort = 4455, string ObsPassword = "",
        string? TwitchAccess = null, string? TwitchRefresh = null, string? TwitchLastSub = null,
        string TimerFormat = TimerSettings.DefaultFormat, string TimerEndText = "", bool TimerAutoStart = true,
        bool SleepOnLock = true, int SleepIdleMinutes = 0, bool SleepDimOnly = false, string? SleepMode = null,
        bool? UsageConsent = null, string? UsageId = null, string? UsageLastDay = null);

    /// <summary>Réglages par défaut si le fichier manque ou est illisible.</summary>
    public ObsSettings LoadObs()
    {
        var s = Read();
        try
        {
            return new ObsSettings { Enabled = s.ObsEnabled, Host = s.ObsHost, Port = s.ObsPort, Password = Unprotect(s.ObsPassword) };
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return new ObsSettings(); // fichier venu d'un autre ordinateur
        }
    }

    public void SaveObs(ObsSettings o) =>
        Update(s => s with { ObsEnabled = o.Enabled, ObsHost = o.Host, ObsPort = o.Port, ObsPassword = Protect(o.Password) });

    public TwitchSettings LoadTwitch()
    {
        var s = Read();
        try
        {
            return new TwitchSettings(UnprotectOrNull(s.TwitchAccess), UnprotectOrNull(s.TwitchRefresh), s.TwitchLastSub);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return new TwitchSettings(LastSub: s.TwitchLastSub);
        }
    }

    public void SaveTwitch(TwitchSettings t) => Update(s => s with
    {
        TwitchAccess = ProtectOrNull(t.AccessToken), TwitchRefresh = ProtectOrNull(t.RefreshToken), TwitchLastSub = t.LastSub,
    });

    public TimerSettings LoadTimer()
    {
        var s = Read();
        return new TimerSettings(string.IsNullOrWhiteSpace(s.TimerFormat) ? TimerSettings.DefaultFormat : s.TimerFormat,
                                 s.TimerEndText ?? "", s.TimerAutoStart);
    }

    public void SaveTimer(TimerSettings t) =>
        Update(s => s with { TimerFormat = t.Format, TimerEndText = t.EndText, TimerAutoStart = t.AutoStart });

    public SleepSettings LoadSleep()
    {
        var s = Read();
        // SleepDimOnly : réglage de la version 0.8.0, avant l'horloge
        var mode = Enum.TryParse<SleepMode>(s.SleepMode, ignoreCase: true, out var m) ? m
            : s.SleepDimOnly ? Platform.SleepMode.Dim : Platform.SleepMode.Off;
        return new SleepSettings(s.SleepOnLock, Math.Clamp(s.SleepIdleMinutes, 0, 24 * 60), mode);
    }

    public void SaveSleep(SleepSettings t) =>
        Update(s => s with
        {
            SleepOnLock = t.OnLock, SleepIdleMinutes = t.IdleMinutes, SleepDimOnly = t.Mode == Platform.SleepMode.Dim,
            SleepMode = t.Mode.ToString(),
        });

    public UsageSettings LoadUsage()
    {
        var s = Read();
        return new UsageSettings(s.UsageConsent, s.UsageId, s.UsageLastDay);
    }

    public void SaveUsage(UsageSettings u) =>
        Update(s => s with { UsageConsent = u.Consent, UsageId = u.Id, UsageLastDay = u.LastDay });

    private Stored Read()
    {
        try
        {
            if (JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath), Json) is { } s) return s;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // premier lancement
        }
        return new Stored();
    }

    private void Update(Func<Stored, Stored> change)
    {
        lock (_lock)
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(change(Read()), Json));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, FilePath, overwrite: true);
        }
    }

    private static string? ProtectOrNull(string? secret) => string.IsNullOrEmpty(secret) ? null : Protect(secret);

    private static string? UnprotectOrNull(string? text) => string.IsNullOrEmpty(text) ? null : Unprotect(text);

    // Sous Windows, chiffré avec le compte de l'utilisateur ; ailleurs, fichier lisible par lui seul
    private static string Protect(string secret)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        if (OperatingSystem.IsWindows()) bytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    private static string Unprotect(string text)
    {
        var bytes = Convert.FromBase64String(text);
        if (OperatingSystem.IsWindows()) bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }
}
