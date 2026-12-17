using System.Diagnostics;
using EspDeck.Core.Platform;

namespace EspDeck.App;

/// <summary>Conseils affichés quand une carte branchée n'apparaît pas comme port série.</summary>
public static class UsbHelp
{
    /// <summary>Page officielle du pilote CH341SER chez WCH, le fabricant de la puce USB de la carte.</summary>
    public const string DriverPage = "https://www.wch-ic.com/downloads/CH341SER_EXE.html";

    public const string MissingDriver = "La carte est branchée, mais le pilote USB (CH340) n'est pas installé sur cet ordinateur.";
    public const string DriverSteps = "Téléchargez CH341SER.EXE, lancez-le et cliquez sur INSTALL, puis débranchez et rebranchez la carte.";
    public const string BadConnection =
        "Windows ne reconnaît pas un appareil USB. Si c'est la carte, changez de câble (certains ne font que la charge) " +
        "ou branchez-la directement sur un port à l'arrière du PC.";

    /// <summary>Message pour la fenêtre d'installation, quand aucun port n'est trouvé.</summary>
    public static string NoBoard(UsbProblem problem) => problem switch
    {
        UsbProblem.MissingDriver => MissingDriver + " " + DriverSteps,
        UsbProblem.BadConnection => BadConnection,
        _ => "Aucune carte détectée. Branchez-la avec un câble qui transmet les données.",
    };

    public static void OpenDriverPage() =>
        Process.Start(new ProcessStartInfo { FileName = DriverPage, UseShellExecute = true })?.Dispose();
}
