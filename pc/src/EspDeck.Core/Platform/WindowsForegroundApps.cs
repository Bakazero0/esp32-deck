using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace EspDeck.Core.Platform;

/// <summary>Programme de la fenêtre au premier plan, et programmes qui ont une fenêtre visible.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsForegroundApps : IForegroundApps
{
    // Les applications du Store s'affichent dans une fenêtre de ce processus : le vrai programme est dans une fenêtre enfant
    private const string FrameHost = "ApplicationFrameHost";

    private readonly Dictionary<uint, (string Name, string Title)?> _names = []; // lire un nom de processus coûte cher
    private readonly object _lock = new();

    public string? Foreground()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero) return null;
        return AppOf(window)?.Name;
    }

    public IReadOnlyList<RunningApp> Running()
    {
        var windows = new List<IntPtr>();
        EnumWindows((window, _) =>
        {
            // Fenêtres principales visibles et titrées, comme dans la barre des tâches
            if (IsWindowVisible(window) && GetWindowTextLength(window) > 0 && GetWindow(window, GwOwner) == IntPtr.Zero)
                windows.Add(window);
            return true;
        }, IntPtr.Zero);
        return windows.Select(AppOf).OfType<RunningApp>()
            .Where(a => a.Name != "EspDeck" && a.Name != FrameHost && a.Name != "explorer")
            .DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private RunningApp? AppOf(IntPtr window)
    {
        GetWindowThreadProcessId(window, out uint pid);
        var app = NameOf(pid);
        if (app?.Name == FrameHost)
        {
            uint inner = 0;
            EnumChildWindows(window, (child, _) =>
            {
                GetWindowThreadProcessId(child, out uint childPid);
                if (childPid == pid) return true;
                inner = childPid;
                return false;
            }, IntPtr.Zero);
            if (inner != 0) app = NameOf(inner);
        }
        return app is { } a ? new RunningApp(a.Name, a.Title) : null;
    }

    private (string Name, string Title)? NameOf(uint pid)
    {
        lock (_lock)
        {
            if (_names.TryGetValue(pid, out var known)) return known;
            if (_names.Count > 500) _names.Clear(); // les numéros de processus finissent par resservir
            (string, string)? found = null;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                string name = process.ProcessName, title = name;
                try
                {
                    if (process.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 and < 40 } description) title = description.Trim();
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // programme lancé en administrateur : on garde son nom
                }
                found = (name, title);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                return null; // processus terminé : rien à retenir
            }
            return _names[pid] = found;
        }
    }

    private const uint GwOwner = 4;

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
