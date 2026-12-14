using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EspDeck.Core.Obs;

namespace EspDeck.Core.Profiles;

/// <summary>
/// Réglages propres à cet ordinateur (connexion à OBS), séparés du profil que l'on peut vouloir partager.
/// </summary>
public sealed class SettingsStore(string folder)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private string FilePath => Path.Combine(folder, "settings.json");

    private sealed record Stored(bool ObsEnabled, string ObsHost, int ObsPort, string ObsPassword);

    /// <summary>Réglages par défaut si le fichier manque ou est illisible.</summary>
    public ObsSettings LoadObs()
    {
        try
        {
            if (JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath), Json) is { } s)
                return new ObsSettings { Enabled = s.ObsEnabled, Host = s.ObsHost, Port = s.ObsPort, Password = Unprotect(s.ObsPassword) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or CryptographicException)
        {
            // premier lancement, ou fichier venu d'un autre ordinateur
        }
        return new ObsSettings();
    }

    public void SaveObs(ObsSettings s)
    {
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new Stored(s.Enabled, s.Host, s.Port, Protect(s.Password)), Json));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, FilePath, overwrite: true);
    }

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
