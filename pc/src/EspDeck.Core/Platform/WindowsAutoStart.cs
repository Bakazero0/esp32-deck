using System.Runtime.Versioning;
using Microsoft.Win32;

namespace EspDeck.Core.Platform;

/// <summary>Lancement de l'application à l'ouverture de la session.</summary>
public interface IAutoStart
{
    bool IsEnabled { get; }
    void Set(bool enabled);
}

/// <summary>Clé « Run » de l'utilisateur : pas besoin des droits d'administrateur.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAutoStart(string command, string valueName = "EspDeck") : IAutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(valueName) as string == command;
        }
    }

    public void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(valueName, command);
        else key.DeleteValue(valueName, throwOnMissingValue: false);
    }
}
