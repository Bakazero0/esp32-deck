using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EspDeck.Core.Twitch;

public enum TwitchStatus
{
    /// <summary>Version compilée sans identifiant d'application Twitch.</summary>
    Unavailable,
    NotLinked,
    /// <summary>Code affiché, en attente de validation dans le navigateur.</summary>
    Linking,
    Connecting,
    Linked,
    /// <summary>Compte relié, mais Twitch ne répond pas (pas d'Internet…).</summary>
    Offline,
}

public sealed record TwitchState
{
    public TwitchStatus Status { get; init; }
    public string? Login { get; init; }

    /// <summary>Null hors direct.</summary>
    public int? Viewers { get; init; }

    public string? LastFollower { get; init; }
    public string? LastSub { get; init; }

    /// <summary>La chaîne ne peut pas avoir d'abonnés (ni affiliée ni partenaire).</summary>
    public bool SubsUnavailable { get; init; }

    public DeviceCode? Code { get; init; }
    public string? Error { get; init; }

    public bool IsLinked => Status == TwitchStatus.Linked;
}

/// <summary>Ce qui est gardé entre deux lancements. Les jetons sont chiffrés par <c>SettingsStore</c>.</summary>
public sealed record TwitchSettings(string? AccessToken = null, string? RefreshToken = null, string? LastSub = null)
{
    public bool HasTokens => !string.IsNullOrEmpty(AccessToken) && !string.IsNullOrEmpty(RefreshToken);
}

/// <summary>
/// Garde la liaison avec la chaîne Twitch : spectateurs et dernier follow toutes les 30 s,
/// abonnements et follows reçus en direct par EventSub.
/// </summary>
public sealed class TwitchService : IAsyncDisposable
{
    /// <summary>Identifiant de l'application ESP32 Deck, enregistrée sur dev.twitch.tv (client public, sans secret).</summary>
    private const string BuiltInClientId = "spjefwxo8uylfxqx7lvtk4azdmy0pt";

    public static string DefaultClientId =>
        Environment.GetEnvironmentVariable("ESPDECK_TWITCH_CLIENT_ID") is { Length: > 0 } id ? id : BuiltInClientId;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);

    private readonly TwitchApi _api;
    private readonly bool _available;
    private readonly Func<TwitchSettings> _load;
    private readonly Action<TwitchSettings> _save;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();
    private readonly SemaphoreSlim _refreshing = new(1);
    private CancellationTokenSource _session = new();
    private TwitchSettings _settings = new();
    private volatile TwitchState _state = new();
    private bool _linkRequested;
    private Task? _loop;

    public TwitchService(HttpClient http, string clientId, Func<TwitchSettings> load, Action<TwitchSettings> save,
        TwitchEndpoints? endpoints = null)
    {
        _api = new TwitchApi(http, clientId, endpoints);
        _available = clientId.Length > 0;
        _load = load;
        _save = save;
    }

    /// <summary>Délai entre deux lectures des spectateurs (réduit par les tests).</summary>
    public TimeSpan Interval { get; init; } = PollInterval;

    public TwitchState State => _state;
    public event Action<TwitchState>? StateChanged;
    public event Action<string>? Log;

    public void Start()
    {
        lock (_lock) _loop ??= Task.Run(RunAsync);
    }

    /// <summary>Demande un code pour relier un compte ; l'état passe à <see cref="TwitchStatus.Linking"/>.</summary>
    public void Link() => Restart(() => _linkRequested = true);

    public void CancelLink() => Restart(() => _linkRequested = false);

    /// <summary>Oublie le compte relié et révoque son jeton.</summary>
    public void Unlink()
    {
        var token = _settings.AccessToken;
        Restart(() =>
        {
            _linkRequested = false;
            Save(new TwitchSettings());
        });
        if (token is not null) _ = Task.Run(async () =>
        {
            try { await _api.RevokeAsync(token, CancellationToken.None); } catch (Exception e) when (IsNetwork(e)) { }
        });
    }

    private void Restart(Action change)
    {
        lock (_lock)
        {
            change();
            _session.Cancel();
            _session = new CancellationTokenSource();
        }
    }

    private async Task RunAsync()
    {
        _settings = _load();
        while (!_cts.IsCancellationRequested)
        {
            CancellationTokenSource linked;
            bool link;
            lock (_lock)
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, _session.Token);
                link = _linkRequested;
            }
            using (linked)
            {
                var ct = linked.Token;
                try
                {
                    if (!_available)
                    {
                        Set(new TwitchState { Status = TwitchStatus.Unavailable });
                        await Task.Delay(Timeout.Infinite, ct);
                    }
                    if (link) await LinkAsync(ct);
                    else if (!_settings.HasTokens)
                    {
                        Set(new TwitchState { Status = TwitchStatus.NotLinked, Error = _state.Error });
                        await Task.Delay(Timeout.Infinite, ct);
                    }
                    else await RunLinkedAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // réglage changé, ou arrêt
                }
                catch (TwitchAuthException e)
                {
                    Log?.Invoke($"Twitch : {e.Message}, compte à relier de nouveau");
                    lock (_lock)
                    {
                        if (!ct.IsCancellationRequested)
                        {
                            _linkRequested = false;
                            Save(_settings with { AccessToken = null, RefreshToken = null });
                        }
                    }
                    Set(new TwitchState { Status = TwitchStatus.NotLinked, Error = $"Liaison à refaire : {e.Message}." });
                }
                catch (Exception e) when (IsNetwork(e))
                {
                    if (_state.Status != TwitchStatus.Offline) Log?.Invoke($"Twitch injoignable ({e.Message})");
                    Set(_state with { Status = link ? TwitchStatus.NotLinked : TwitchStatus.Offline, Code = null,
                                      Error = link ? $"Twitch injoignable ({e.Message})." : null });
                    if (link) lock (_lock) _linkRequested = false;
                    try { await Task.Delay(RetryDelay, ct); } catch (OperationCanceledException) { }
                }
            }
        }
    }

    private async Task LinkAsync(CancellationToken ct)
    {
        var code = await _api.StartDeviceAsync(ct);
        Set(new TwitchState { Status = TwitchStatus.Linking, Code = code });
        var deadline = DateTime.UtcNow.AddSeconds(code.ExpiresIn);
        var interval = TimeSpan.FromSeconds(Math.Max(1, code.Interval));
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(interval, ct);
            if (await _api.PollDeviceAsync(code, ct) is not { } tokens) continue;
            lock (_lock)
            {
                ct.ThrowIfCancellationRequested();
                _linkRequested = false;
                Save(new TwitchSettings(tokens.AccessToken, tokens.RefreshToken));
            }
            Set(new TwitchState { Status = TwitchStatus.Connecting });
            return;
        }
        throw new TwitchAuthException("code expiré");
    }

    private async Task RunLinkedAsync(CancellationToken ct)
    {
        if (_state.Status != TwitchStatus.Offline) Set(_state with { Status = TwitchStatus.Connecting, Code = null, Error = null });
        var user = await WithTokenAsync(token => _api.ValidateAsync(token, ct), ct);
        if (_state.Status != TwitchStatus.Linked) Log?.Invoke($"Twitch : relié à la chaîne {user.Login}");
        Change(s => s with { Status = TwitchStatus.Linked, Login = user.Login, LastSub = _settings.LastSub, Error = null });

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var events = RunEventSubAsync(user, stop.Token);
        try
        {
            while (true)
            {
                var viewers = await WithTokenAsync(token => _api.GetViewersAsync(token, user.UserId, ct), ct);
                var follower = await WithTokenAsync(token => _api.GetLastFollowerAsync(token, user.UserId, ct), ct);
                Change(s => s with { Status = TwitchStatus.Linked, Viewers = viewers, LastFollower = follower?.Name ?? s.LastFollower });
                await Task.Delay(Interval, ct);
            }
        }
        finally
        {
            await stop.CancelAsync();
            await events;
        }
    }

    /// <summary>Appelle Twitch avec le jeton ; s'il a expiré, le renouvelle une fois.</summary>
    private async Task<T> WithTokenAsync<T>(Func<string, Task<T>> call, CancellationToken ct)
    {
        var token = _settings.AccessToken!;
        try
        {
            return await call(token);
        }
        catch (TwitchAuthException)
        {
            await _refreshing.WaitAsync(ct);
            try
            {
                // Un autre appel l'a peut-être déjà renouvelé
                if (_settings.AccessToken == token)
                {
                    var tokens = await _api.RefreshAsync(_settings.RefreshToken!, ct);
                    lock (_lock)
                    {
                        ct.ThrowIfCancellationRequested();
                        Save(_settings with { AccessToken = tokens.AccessToken, RefreshToken = tokens.RefreshToken });
                    }
                }
            }
            finally
            {
                _refreshing.Release();
            }
            return await call(_settings.AccessToken!);
        }
    }

    // --- EventSub : notifications en direct ---

    private async Task RunEventSubAsync(TwitchUser user, CancellationToken ct)
    {
        var url = _api.Endpoints.EventSub;
        bool subscribe = true;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                await socket.ConnectAsync(url, ct);
                var welcome = await ReceiveAsync(socket, TimeSpan.FromSeconds(15), ct)
                              ?? throw new WebSocketException("pas de message d'accueil");
                var session = welcome["payload"]!["session"]!;
                var keepalive = TimeSpan.FromSeconds((session["keepalive_timeout_seconds"]?.GetValue<int>() ?? 10) + 10);
                if (subscribe) await SubscribeAllAsync(user, session["id"]!.GetValue<string>(), ct);
                subscribe = true;
                url = _api.Endpoints.EventSub;

                while (await ReceiveAsync(socket, keepalive, ct) is { } message)
                {
                    switch (message["metadata"]?["message_type"]?.GetValue<string>())
                    {
                        case "notification":
                            OnNotification(message["payload"]!);
                            break;
                        case "session_reconnect":
                            // Twitch déménage la session : les abonnements suivent
                            url = new Uri(message["payload"]!["session"]!["reconnect_url"]!.GetValue<string>());
                            subscribe = false;
                            break;
                        case "revocation":
                            Log?.Invoke($"Twitch : notification « {message["payload"]?["subscription"]?["type"]} » retirée");
                            break;
                    }
                    if (!subscribe) break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (IsNetwork(e) || e is TwitchAuthException)
            {
                // Le relevé toutes les 30 s s'occupe des jetons et signale les coupures
                subscribe = true;
                url = _api.Endpoints.EventSub;
                try { await Task.Delay(RetryDelay, ct); } catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task SubscribeAllAsync(TwitchUser user, string sessionId, CancellationToken ct)
    {
        var broadcaster = new JsonObject { ["broadcaster_user_id"] = user.UserId };
        bool subs = await WithTokenAsync(t => _api.SubscribeAsync(t, sessionId, "channel.subscribe", "1", Clone(broadcaster), ct), ct);
        subs &= await WithTokenAsync(t => _api.SubscribeAsync(t, sessionId, "channel.subscription.message", "1", Clone(broadcaster), ct), ct);
        await WithTokenAsync(t => _api.SubscribeAsync(t, sessionId, "channel.follow", "2",
            new JsonObject { ["broadcaster_user_id"] = user.UserId, ["moderator_user_id"] = user.UserId }, ct), ct);
        Change(s => s with { SubsUnavailable = !subs });
    }

    private static JsonObject Clone(JsonObject o) => (JsonObject)o.DeepClone();

    /// <summary>Nouveau sub (y compris offert ou renouvelé) ou nouveau follow.</summary>
    internal void OnNotification(JsonNode payload)
    {
        var type = payload["subscription"]?["type"]?.GetValue<string>();
        if (payload["event"] is not { } e) return;
        var name = TwitchApi.Person(e).Name;
        switch (type)
        {
            case "channel.subscribe" or "channel.subscription.message":
                lock (_lock) Save(_settings with { LastSub = name });
                Change(s => s with { LastSub = name });
                Log?.Invoke($"Twitch : nouveau sub de {name}");
                break;
            case "channel.follow":
                Change(s => s with { LastFollower = name });
                break;
        }
    }

    private static async Task<JsonObject?> ReceiveAsync(ClientWebSocket socket, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, limit.Token);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                message.Write(buffer, 0, result.Count);
                if (result.EndOfMessage) break;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Twitch ne donne plus de nouvelles");
        }
        return JsonNode.Parse(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length)) as JsonObject;
    }

    private void Save(TwitchSettings settings)
    {
        _settings = settings;
        try
        {
            _save(settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log?.Invoke($"Réglages Twitch non enregistrés : {e.Message}");
        }
    }

    private static bool IsNetwork(Exception e) =>
        e is HttpRequestException or WebSocketException or TimeoutException or JsonException or IOException
            or InvalidOperationException
            // délai dépassé : les annulations demandées sont traitées avant
            or OperationCanceledException;

    private void Set(TwitchState state) => Change(_ => state);

    private void Change(Func<TwitchState, TwitchState> change)
    {
        TwitchState state;
        lock (_lock)
        {
            state = change(_state);
            _state = state;
        }
        StateChanged?.Invoke(state);
    }

    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_lock)
        {
            _cts.Cancel();
            loop = _loop;
        }
        if (loop is not null) await loop;
    }
}
