using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using EspDeck.Core.Actions;

namespace EspDeck.Core.Platform;

/// <summary>Met au premier plan la fenêtre d'un programme déjà lancé.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsWindowActivator : IWindowActivator
{
    private const int ShowRestore = 9;

    public bool TryActivate(string program)
    {
        // Un programme réduit dans la zone de notification n'a pas de fenêtre : on le relance
        var window = program.StartsWith(WindowsAppCatalog.ShellPrefix, StringComparison.OrdinalIgnoreCase)
            ? FindByAppId(program[WindowsAppCatalog.ShellPrefix.Length..])
            : FindByProcessName(Path.GetFileNameWithoutExtension(program));
        if (window == IntPtr.Zero) return false;

        if (IsIconic(window)) ShowWindowAsync(window, ShowRestore);
        // Windows refuse le premier plan à un programme qui n'a pas reçu la dernière entrée
        WindowsInputSimulator.SendNoOp();
        return SetForegroundWindow(window);
    }

    private static IntPtr FindByProcessName(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try
        {
            return processes.Select(p => p.MainWindowHandle).FirstOrDefault(h => h != IntPtr.Zero);
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    /// <summary>Fenêtre d'une application du Store, d'après l'identifiant de son processus.</summary>
    private static IntPtr FindByAppId(string appId)
    {
        var found = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindowTextLength(window) == 0) return true;
            GetWindowThreadProcessId(window, out uint pid);
            if (!string.Equals(ProcessAppId(pid), appId, StringComparison.OrdinalIgnoreCase)) return true;
            found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static string? ProcessAppId(uint pid)
    {
        var process = OpenProcess(QueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            uint length = 256;
            var text = new StringBuilder((int)length);
            return GetApplicationUserModelId(process, ref length, text) == 0 ? text.ToString() : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private const uint QueryLimitedInformation = 0x1000;

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder appId);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
}
