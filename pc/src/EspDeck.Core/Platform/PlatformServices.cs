using System.IO.Ports;
using EspDeck.Core.Actions;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Platform;

/// <summary>Choix des implémentations propres au système d'exploitation.</summary>
public static class PlatformServices
{
    public static IInputSimulator CreateInputSimulator()
    {
        if (OperatingSystem.IsWindows()) return new WindowsInputSimulator();
        return new UnsupportedInputSimulator();
    }

    public static IWindowActivator CreateWindowActivator()
    {
        if (OperatingSystem.IsWindows()) return new WindowsWindowActivator();
        return new UnsupportedWindowActivator();
    }

    /// <summary>Null si le volume par application n'est pas pris en charge sur ce système.</summary>
    public static IAudioMixer? CreateAudioMixer() => OperatingSystem.IsWindows() ? new WindowsAudioMixer() : null;

    /// <summary>Null si le verrouillage et l'inactivité de la session ne sont pas lisibles sur ce système.</summary>
    public static ISessionWatcher? CreateSessionWatcher() => OperatingSystem.IsWindows() ? new WindowsSessionWatcher() : null;

    /// <summary>Null si la lecture en cours n'est pas lisible sur ce système.</summary>
    public static IMediaInfo? CreateMediaInfo()
    {
#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return new WindowsMediaInfo();
#endif
        return null;
    }

    /// <summary>Null si le programme au premier plan n'est pas lisible sur ce système.</summary>
    public static IForegroundApps? CreateForegroundApps() => OperatingSystem.IsWindows() ? new WindowsForegroundApps() : null;

    /// <summary>Null si la liste des applications n'est pas disponible sur ce système.</summary>
    public static IAppCatalog? CreateAppCatalog() => OperatingSystem.IsWindows() ? new WindowsAppCatalog() : null;

    /// <summary>Argument donné à l'application lancée avec la session : elle reste dans la zone de notification.</summary>
    public const string MinimizedArg = "--minimized";

    /// <summary>Null si le lancement automatique n'est pas pris en charge sur ce système.</summary>
    public static IAutoStart? CreateAutoStart() =>
        OperatingSystem.IsWindows() ? new WindowsAutoStart($"\"{Environment.ProcessPath}\" {MinimizedArg}") : null;

    /// <summary>Ports série susceptibles d'être l'appareil (CH340).</summary>
    public static IReadOnlyList<string> CandidatePorts()
    {
        var ports = SerialPort.GetPortNames();
        if (OperatingSystem.IsMacOS())
            return ports.Where(p => p.StartsWith("/dev/cu.", StringComparison.Ordinal)
                                    && (p.Contains("usbserial") || p.Contains("wchusbserial"))).ToList();
        if (OperatingSystem.IsLinux())
            return ports.Where(p => p.Contains("ttyUSB") || p.Contains("ttyACM")).ToList();
        return ports.OrderBy(p => p.Length).ThenBy(p => p, StringComparer.Ordinal).ToList();
    }

    /// <summary>Ports où une carte à puce CH340 est branchée, qu'elle contienne ou non le firmware du deck.</summary>
    public static IReadOnlyList<string> BoardPorts()
    {
        var ports = CandidatePorts();
        return OperatingSystem.IsWindows() ? ports.Intersect(WindowsUsbPorts.Ch340(), StringComparer.OrdinalIgnoreCase).ToList() : ports;
    }

    /// <summary>Ce qui empêche peut-être une carte branchée d'être vue (pilote manquant, câble) ; seulement sous Windows.</summary>
    public static UsbProblem UsbProblem()
    {
        if (!OperatingSystem.IsWindows()) return Platform.UsbProblem.None;
        try
        {
            return WindowsUsbDevices.Problem();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return Platform.UsbProblem.None;
        }
    }

    // Sans prise en charge, l'action se contente de lancer le programme
    private sealed class UnsupportedWindowActivator : IWindowActivator
    {
        public bool TryActivate(string program) => false;
    }

    private sealed class UnsupportedInputSimulator : IInputSimulator
    {
        public void SendHotkey(Hotkey hotkey) =>
            throw new PlatformNotSupportedException("raccourcis clavier pas encore pris en charge sur ce système");

        public void SendMedia(MediaCommand command) =>
            throw new PlatformNotSupportedException("touches multimédia pas encore prises en charge sur ce système");
    }
}
