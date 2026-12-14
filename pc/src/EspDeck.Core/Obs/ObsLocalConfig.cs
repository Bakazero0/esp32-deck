using System.Text.Json;

namespace EspDeck.Core.Obs;

/// <summary>Réglages du serveur WebSocket d'OBS installé sur cet ordinateur.</summary>
public sealed record ObsLocalConfig(bool ServerEnabled, int Port, string Password)
{
    /// <summary>Null si OBS n'est pas installé ou si son serveur n'a jamais été configuré.</summary>
    public static ObsLocalConfig? Read()
    {
        // %APPDATA% sous Windows, ~/Library/Application Support sous macOS
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "obs-studio", "plugin_config", "obs-websocket", "config.json");
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                      or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static ObsLocalConfig Parse(string json)
    {
        using var config = JsonDocument.Parse(json);
        var root = config.RootElement;
        bool authentication = !root.TryGetProperty("auth_required", out var auth) || auth.GetBoolean();
        return new ObsLocalConfig(
            root.GetProperty("server_enabled").GetBoolean(),
            root.GetProperty("server_port").GetInt32(),
            authentication ? root.GetProperty("server_password").GetString() ?? "" : "");
    }
}
