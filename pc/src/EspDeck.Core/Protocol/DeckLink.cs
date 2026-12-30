using System.Collections.Concurrent;
using System.IO.Ports;

namespace EspDeck.Core.Protocol;

public class DeckException(string message) : Exception(message);

/// <summary>
/// Liaison série avec l'appareil : envoi de requêtes (avec répétition si pas de réponse)
/// et réception des événements spontanés.
/// </summary>
public sealed class DeckLink : IDisposable
{
    public const int BaudRate = 921600;

    private readonly SerialPort _port;
    private readonly Thread _reader;
    private readonly ConcurrentDictionary<byte, TaskCompletionSource<Frame>> _pending = new();
    private readonly Lock _writeLock = new();
    private int _seq;
    private volatile bool _closed;

    public string PortName => _port.PortName;
    public bool IsClosed => _closed;

    /// <summary>Message spontané de l'appareil (BUTTON, PAGE, LOG). Appelé sur le thread de lecture.</summary>
    public event Action<Frame>? EventReceived;

    /// <summary>Port fermé ou carte débranchée.</summary>
    public event Action? Closed;

    private DeckLink(SerialPort port)
    {
        _port = port;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = $"DeckLink {port.PortName}" };
        _reader.Start();
    }

    public static DeckLink Open(string portName)
    {
        var port = new SerialPort(portName, BaudRate)
        {
            // DTR/RTS pilotent le reset de la carte via le CH340 : on ne les touche pas
            DtrEnable = false,
            RtsEnable = false,
            ReadTimeout = 200,
            WriteTimeout = 2000,
        };
        port.Open();
        return new DeckLink(port);
    }

    public async Task<Frame> RequestAsync(FrameType type, ReadOnlyMemory<byte> payload,
        int attempts = 3, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        byte seq = (byte)Interlocked.Increment(ref _seq);
        var wait = timeout ?? TimeSpan.FromSeconds(1);
        var frame = FrameCodec.Encode(type, seq, payload.Span);

        for (int attempt = 0; attempt < attempts; attempt++)
        {
            // Même seq à chaque essai : l'appareil reconnaît une répétition
            var tcs = new TaskCompletionSource<Frame>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[seq] = tcs;
            Write(frame);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(wait, ct));
            if (done == tcs.Task) return await tcs.Task;
            ct.ThrowIfCancellationRequested();
            if (_closed) break;
        }
        _pending.TryRemove(seq, out _);
        throw new DeckException($"pas de réponse de l'appareil ({type})");
    }

    /// <summary>Trame sans réponse attendue (parties d'une image de page web) : rien n'est répété.</summary>
    public void Send(FrameType type, ReadOnlySpan<byte> payload) =>
        Write(FrameCodec.Encode(type, (byte)Interlocked.Increment(ref _seq), payload));

    private void Write(byte[] frame)
    {
        if (_closed) throw new DeckException("liaison fermée");
        try
        {
            lock (_writeLock) _port.Write(frame, 0, frame.Length);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException)
        {
            Close();
            throw new DeckException("liaison perdue : " + e.Message);
        }
    }

    private void ReadLoop()
    {
        var buffer = new List<byte>(8192);
        var chunk = new byte[4096];
        while (!_closed)
        {
            int n;
            try
            {
                n = _port.Read(chunk, 0, chunk.Length);
            }
            catch (TimeoutException)
            {
                continue;
            }
            catch (Exception) when (_closed)
            {
                break;
            }
            catch (Exception)
            {
                Close();
                break;
            }

            for (int i = 0; i < n; i++)
            {
                if (chunk[i] != 0)
                {
                    if (buffer.Count < 16384) buffer.Add(chunk[i]);
                    continue;
                }
                if (buffer.Count > 0 && FrameCodec.Decode(buffer.ToArray()) is { } frame) Dispatch(frame);
                buffer.Clear();
            }
        }
    }

    private void Dispatch(Frame frame)
    {
        if (frame.IsEvent)
        {
            EventReceived?.Invoke(frame);
            return;
        }
        if (_pending.TryRemove(frame.Seq, out var tcs)) tcs.TrySetResult(frame);
    }

    private void Close()
    {
        if (_closed) return;
        _closed = true;
        try { _port.Close(); } catch { /* port déjà perdu */ }
        foreach (var tcs in _pending.Values) tcs.TrySetException(new DeckException("liaison fermée"));
        _pending.Clear();
        Closed?.Invoke();
    }

    public void Dispose() => Close();
}
