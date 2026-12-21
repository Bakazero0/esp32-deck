using System.Text;
using EspDeck.Core.Flashing;

namespace EspDeck.Core.Diagnostics;

/// <summary>
/// Redémarre la carte et lit ce que la puce écrit au démarrage (115 200 bauds) : cause du redémarrage,
/// mode d'amorçage, et message d'erreur si le firmware plante.
/// </summary>
public static class BootLog
{
    public const int MaxLength = 6000;

    public static string Capture(IFlashPort port, int durationMs = 4000)
    {
        port.BaudRate = EspFlasher.RomBaudRate;
        port.DiscardInput();
        port.SetLines(resetLow: true, bootLow: false);
        Thread.Sleep(100);
        port.SetLines(resetLow: false, bootLow: false);

        var bytes = new List<byte>();
        var buffer = new byte[1024];
        var end = Environment.TickCount64 + durationMs;
        while (Environment.TickCount64 < end && bytes.Count < 64 * 1024)
        {
            int n = port.Read(buffer, 100);
            for (int i = 0; i < n; i++) bytes.Add(buffer[i]);
        }
        return Printable(bytes);
    }

    /// <summary>Garde les lignes lisibles : les trames binaires du deck ne sont que du bruit ici.</summary>
    public static string Printable(IReadOnlyList<byte> bytes)
    {
        var lines = new List<string>();
        var line = new StringBuilder();
        int noise = 0;
        void Flush()
        {
            var text = line.ToString().Trim();
            if (text.Length >= 3 && noise * 4 <= text.Length) lines.Add(text);
            line.Clear();
            noise = 0;
        }
        foreach (var b in bytes)
        {
            if (b == '\n') Flush();
            else if (b is >= 32 and < 127 or (byte)'\t') line.Append((char)b);
            else if (b != '\r') noise++;
        }
        Flush();
        var all = string.Join('\n', lines);
        return all.Length <= MaxLength ? all : all[..MaxLength] + "\n…";
    }
}
