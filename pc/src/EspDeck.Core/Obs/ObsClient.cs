using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EspDeck.Core.Obs;

/// <summary>Demande refusée par OBS (<paramref name="code"/> : RequestStatus d'obs-websocket).</summary>
public sealed class ObsException(string message, int code = 0) : Exception(message)
{
    public const int NotReady = 207;
    public const int NotFound = 600;
    public int Code => code;
}

/// <summary>Mot de passe absent ou refusé.</summary>
public sealed class ObsAuthenticationException() : Exception("mot de passe refusé par OBS");

/// <summary>Connexion au serveur obs-websocket 5 intégré à OBS (28 et suivants).</summary>
public sealed class ObsClient : IDisposable
{
    private const int AuthenticationFailed = 4009;
    // General, Config, Scenes, Inputs, Outputs
    private const int Subscriptions = 1 | 2 | 4 | 8 | 64;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _sending = new(1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private int _nextId;

    private ObsClient() { }

    public static async Task<ObsClient> ConnectAsync(string host, int port, string? password, CancellationToken ct)
    {
        var client = new ObsClient();
        try
        {
            await client._socket.ConnectAsync(new UriBuilder("ws", host, port).Uri, ct);
            await client.IdentifyAsync(password, ct);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task IdentifyAsync(string? password, CancellationToken ct)
    {
        var hello = await ReceiveAsync(ct) ?? throw new WebSocketException("connexion fermée par OBS");
        var identify = new JsonObject { ["rpcVersion"] = 1, ["eventSubscriptions"] = Subscriptions };
        if (hello.GetProperty("d").TryGetProperty("authentication", out var auth))
        {
            if (string.IsNullOrEmpty(password)) throw new ObsAuthenticationException();
            identify["authentication"] = Authenticate(password,
                auth.GetProperty("salt").GetString()!, auth.GetProperty("challenge").GetString()!);
        }
        await SendAsync(1, identify, ct);

        if (await ReceiveAsync(ct) is { } answer && answer.GetProperty("op").GetInt32() == 2) return;
        if ((int?)_socket.CloseStatus == AuthenticationFailed) throw new ObsAuthenticationException();
        throw new WebSocketException($"connexion refusée par OBS ({_socket.CloseStatusDescription})");
    }

    internal static string Authenticate(string password, string salt, string challenge)
    {
        static string Hash(string text) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return Hash(Hash(password + salt) + challenge);
    }

    /// <summary>Lit les messages jusqu'à la fermeture. <paramref name="onEvent"/> ne doit pas attendre de réponse d'OBS.</summary>
    public async Task ListenAsync(Action<string, JsonElement> onEvent, CancellationToken ct)
    {
        try
        {
            while (await ReceiveAsync(ct) is { } message)
            {
                var data = message.GetProperty("d");
                switch (message.GetProperty("op").GetInt32())
                {
                    case 5:
                        onEvent(data.GetProperty("eventType").GetString()!,
                            data.TryGetProperty("eventData", out var eventData) ? eventData : default);
                        break;
                    case 7 when _pending.TryRemove(data.GetProperty("requestId").GetString()!, out var request):
                        request.TrySetResult(data);
                        break;
                }
            }
        }
        finally
        {
            foreach (var request in _pending.Values) request.TrySetException(new ObsException("connexion à OBS perdue"));
        }
    }

    /// <summary>Envoie une demande et attend sa réponse. <see cref="ListenAsync"/> doit être en cours.</summary>
    public async Task<JsonElement> RequestAsync(string type, JsonObject? data = null, CancellationToken ct = default)
    {
        var id = Interlocked.Increment(ref _nextId).ToString();
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        try
        {
            await SendAsync(6, new JsonObject { ["requestType"] = type, ["requestId"] = id, ["requestData"] = data }, ct);
            var response = await answer.Task.WaitAsync(RequestTimeout, ct);
            var status = response.GetProperty("requestStatus");
            if (!status.GetProperty("result").GetBoolean())
                throw new ObsException(status.TryGetProperty("comment", out var comment) ? comment.GetString()! : type,
                    status.GetProperty("code").GetInt32());
            return response.TryGetProperty("responseData", out var responseData) ? responseData : default;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task SendAsync(int op, JsonObject data, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(new JsonObject { ["op"] = op, ["d"] = data }.ToJsonString());
        await _sending.WaitAsync(ct);
        try { await _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct); }
        finally { _sending.Release(); }
    }

    /// <summary>Message suivant, ou null quand OBS ferme la connexion.</summary>
    private async Task<JsonElement?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new ArrayBufferWriter<byte>();
        while (true)
        {
            var part = await _socket.ReceiveAsync(buffer.GetMemory(8192), ct);
            if (part.MessageType == WebSocketMessageType.Close) return null;
            buffer.Advance(part.Count);
            if (!part.EndOfMessage) continue;
            using var json = JsonDocument.Parse(buffer.WrittenMemory);
            return json.RootElement.Clone();
        }
    }

    public void Dispose() => _socket.Dispose();
}
