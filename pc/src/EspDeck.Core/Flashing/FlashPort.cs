using System.IO.Ports;

namespace EspDeck.Core.Flashing;

/// <summary>Port série vu par <see cref="EspFlasher"/> ; remplacé par une fausse carte dans les tests.</summary>
public interface IFlashPort : IDisposable
{
    int BaudRate { set; }

    /// <summary>Lit ce qui est arrivé, ou 0 si rien n'arrive dans le délai.</summary>
    int Read(byte[] buffer, int timeoutMs);

    void Write(byte[] data);
    void DiscardInput();

    /// <summary>Broches de la carte, au travers du CH340 : EN (redémarrage) et IO0 (mode programmation).</summary>
    void SetLines(bool resetLow, bool bootLow);
}

public sealed class SerialFlashPort : IFlashPort
{
    private readonly SerialPort _port;

    public SerialFlashPort(string name)
    {
        _port = new SerialPort(name, EspFlasher.RomBaudRate)
        {
            DtrEnable = false, RtsEnable = false, WriteTimeout = 10_000,
            ReadBufferSize = 1 << 19, // la lecture de la flash arrive par rafales de 256 Ko
        };
        _port.Open();
    }

    public int BaudRate { set => _port.BaudRate = value; }

    public int Read(byte[] buffer, int timeoutMs)
    {
        _port.ReadTimeout = Math.Max(1, timeoutMs);
        try
        {
            return _port.Read(buffer, 0, buffer.Length);
        }
        catch (TimeoutException)
        {
            return 0;
        }
    }

    public void Write(byte[] data) => _port.Write(data, 0, data.Length);
    public void DiscardInput() => _port.DiscardInBuffer();

    public void SetLines(bool resetLow, bool bootLow)
    {
        _port.DtrEnable = bootLow;
        _port.RtsEnable = resetLow;
    }

    public void Dispose() => _port.Dispose();
}
