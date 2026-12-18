using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace EspDeck.Core.Platform;

/// <summary>Verrouillage de la session (WTS) et dernier appui clavier/souris (GetLastInputInfo).</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSessionWatcher : ISessionWatcher
{
    public SessionActivity Read() => new(IsLocked(), Idle());

    private static TimeSpan Idle()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        uint elapsed = unchecked((uint)Environment.TickCount - info.Time); // les deux compteurs bouclent ensemble
        return TimeSpan.FromMilliseconds(elapsed);
    }

    private static bool IsLocked()
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, CurrentSession, SessionInfoEx, out var buffer, out var bytes)) return false;
        try
        {
            // WTSINFOEXW : Level, puis (aligné sur 8 octets) SessionId, SessionState, SessionFlags
            if (bytes < 20 || Marshal.ReadInt32(buffer) != 1) return false;
            return Marshal.ReadInt32(buffer, 16) == SessionStateLock;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    private const int CurrentSession = -1;
    private const int SessionInfoEx = 25;
    private const int SessionStateLock = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("wtsapi32.dll")]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
