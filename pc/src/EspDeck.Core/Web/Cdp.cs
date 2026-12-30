using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EspDeck.Core.Web;

public class CdpException(string message) : Exception(message);

/// <summary>
/// Liaison avec une page d'Edge ou de Chrome par le protocole des outils de développement (CDP) :
/// des commandes JSON numérotées, et des événements envoyés par le navigateur.
/// </summary>
public sealed class CdpSession : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private int _nextId;
    private Task? _reader;

    /// <summary>Nom de l'événement et ses paramètres ; appelé sur le fil de lecture.</summary>
    public event Action<string, JsonElement>? Event;

    /// <summary>La liaison s'est coupée (navigateur fermé ou planté).</summary>
    public event Action? Closed;

    public static async Task<CdpSession> ConnectAsync(Uri url, CancellationToken ct)
    {
        var session = new CdpSession();
        session._socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        await session._socket.ConnectAsync(url, ct);
        session._reader = Task.Run(session.ReadLoopAsync);
        return session;
    }

    public async Task<JsonElement> SendAsync(string method, object? parameters = null, CancellationToken ct = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var waiter = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiter;
        var message = new JsonObject { ["id"] = id, ["method"] = method };
        if (parameters is not null) message["params"] = JsonSerializer.SerializeToNode(parameters);
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        await _sendLock.WaitAsync(ct);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
        }
        finally
        {
            _sendLock.Release();
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var cancel = timeout.Token.Register(() => waiter.TrySetCanceled());
        try
        {
            return await waiter.Task;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (_socket.State == WebSocketState.Open)
            {
                var result = await _socket.ReceiveAsync(buffer, _cts.Token);
                if (result.MessageType == WebSocketMessageType.Close) break;
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;
                Dispatch(message.GetBuffer().AsSpan(0, (int)message.Length));
                message.SetLength(0);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // fermeture
        }
        foreach (var waiter in _pending.Values) waiter.TrySetException(new CdpException("navigateur déconnecté"));
        Closed?.Invoke();
    }

    private void Dispatch(ReadOnlySpan<byte> json)
    {
        using var doc = JsonDocument.Parse(json.ToArray());
        var root = doc.RootElement;
        if (root.TryGetProperty("id", out var idElement))
        {
            if (!_pending.TryGetValue(idElement.GetInt32(), out var waiter)) return;
            if (root.TryGetProperty("error", out var error))
                waiter.TrySetException(new CdpException(error.TryGetProperty("message", out var m) ? m.GetString() ?? "erreur" : "erreur"));
            else
                waiter.TrySetResult(root.TryGetProperty("result", out var r) ? r.Clone() : default);
            return;
        }
        if (root.TryGetProperty("method", out var method))
            Event?.Invoke(method.GetString() ?? "", root.TryGetProperty("params", out var p) ? p.Clone() : default);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            if (_socket.State == WebSocketState.Open)
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is WebSocketException or TimeoutException or OperationCanceledException)
        {
            // déjà fermé
        }
        if (_reader is not null) await _reader.WaitAsync(TimeSpan.FromSeconds(2)).ContinueWith(_ => { });
        _socket.Dispose();
    }
}
