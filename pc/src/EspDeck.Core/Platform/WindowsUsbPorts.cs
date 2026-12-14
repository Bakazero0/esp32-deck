using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace EspDeck.Core.Platform;

/// <summary>Ports COM créés par les puces USB-série de WCH (CH340 et proches), d'après le registre.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsUsbPorts
{
    private const string UsbKey = @"SYSTEM\CurrentControlSet\Enum\USB";
    private const string WchVendor = "VID_1A86&";

    /// <summary>Y compris les cartes débranchées, dont Windows garde la trace.</summary>
    public static IEnumerable<string> Ch340()
    {
        using var usb = Registry.LocalMachine.OpenSubKey(UsbKey);
        foreach (var name in usb?.GetSubKeyNames().Where(n => n.StartsWith(WchVendor, StringComparison.OrdinalIgnoreCase)) ?? [])
        {
            using var device = usb!.OpenSubKey(name);
            foreach (var instance in device?.GetSubKeyNames() ?? [])
                if (PortName(device!, instance) is { } port) yield return port;
        }
    }

    private static string? PortName(RegistryKey device, string instance)
    {
        try
        {
            using var parameters = device.OpenSubKey(instance + @"\Device Parameters");
            return parameters?.GetValue("PortName") as string;
        }
        catch (SecurityException)
        {
            return null;
        }
    }
}
