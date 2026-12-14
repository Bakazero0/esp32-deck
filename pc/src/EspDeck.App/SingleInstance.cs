using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace EspDeck.App;

/// <summary>
/// Une seule instance à la fois (elle occupe le port série) : un second lancement
/// demande à la première d'afficher sa fenêtre.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string Name = "EspDeck-single-instance";

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();

    private SingleInstance(Mutex mutex) => _mutex = mutex;

    /// <summary>Null si l'application tourne déjà ; sa fenêtre a alors été demandée.</summary>
    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: true, Name, out bool created);
        if (created) return new SingleInstance(mutex);
        mutex.Dispose();
        try
        {
            // Sans cela, Windows empêcherait l'autre processus de passer au premier plan
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(AnyProcess);
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            // l'autre instance est en train de se fermer
        }
        return null;
    }

    /// <summary>Appelle <paramref name="onActivate"/> (hors du thread d'interface) à chaque nouveau lancement.</summary>
    public void Listen(Action onActivate) => Task.Run(async () =>
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_cts.Token);
                onActivate();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                await Task.Delay(500);
            }
        }
    });

    public void Dispose()
    {
        _cts.Cancel();
        _mutex.Dispose();
    }

    private const int AnyProcess = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
