using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace EspDeck.Core.Platform;

/// <summary>Ce qui empêche une carte branchée d'apparaître comme port série.</summary>
public enum UsbProblem
{
    None,

    /// <summary>La puce CH340 est vue par Windows, mais aucun pilote ne l'a prise en charge.</summary>
    MissingDriver,

    /// <summary>
    /// Un appareil USB n'a pas pu se présenter (« Périphérique USB inconnu ») : presque toujours un câble
    /// ou un port défaillant. Ce n'est pas forcément la carte, d'où un message prudent.
    /// </summary>
    BadConnection,
}

/// <summary>Appareils USB présents, lus par le gestionnaire de configuration de Windows (cfgmgr32).</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsUsbDevices
{
    // CH340 / CH340G / CH340C : le pilote CH341SER de WCH
    private const string Ch340Prefix = @"USB\VID_1A86&PID_7523";

    // Windows nomme USB\VID_0000&PID_000x les appareils dont l'énumération a échoué
    private const string FailedPrefix = @"USB\VID_0000&";

    private const int CrSuccess = 0;
    private const uint FilterEnumerator = 0x1, FilterPresent = 0x100;
    private const uint DnHasProblem = 0x400;
    private const uint ProbNotConfigured = 1, ProbFailedInstall = 28;

    public static UsbProblem Problem()
    {
        bool badConnection = false;
        foreach (var id in PresentUsbDevices())
        {
            if (id.StartsWith(Ch340Prefix, StringComparison.OrdinalIgnoreCase) && NeedsDriver(id)) return UsbProblem.MissingDriver;
            if (id.StartsWith(FailedPrefix, StringComparison.OrdinalIgnoreCase)) badConnection = true;
        }
        return badConnection ? UsbProblem.BadConnection : UsbProblem.None;
    }

    private static List<string> PresentUsbDevices()
    {
        const uint flags = FilterEnumerator | FilterPresent;
        // La liste peut grandir entre les deux appels si un appareil arrive : on recommence
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_ID_List_SizeW(out uint length, "USB", flags) != CrSuccess || length == 0) return [];
            var buffer = new char[length];
            if (CM_Get_Device_ID_ListW("USB", buffer, length, flags) == CrSuccess)
                return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
        }
        return [];
    }

    private static bool NeedsDriver(string id) =>
        CM_Locate_DevNodeW(out uint node, id, 0) == CrSuccess
        && CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) == CrSuccess
        && (status & DnHasProblem) != 0
        && problem is ProbNotConfigured or ProbFailedInstall;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
}
