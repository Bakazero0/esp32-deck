using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using EspDeck.Core.Actions;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Obs;

public enum ObsStatus { Disabled, Searching, WrongPassword, Connected }

/// <summary>Durée d'un enregistrement ou d'un direct, calculée entre deux nouvelles d'OBS.</summary>
public sealed record ObsOutput(bool Active, bool Paused, TimeSpan Base, DateTime Since)
{
    public static readonly ObsOutput Off = new(false, false, TimeSpan.Zero, default);
    public TimeSpan Elapsed(DateTime now) => Paused ? Base : Base + (now - Since);

    /// <summary>
    /// Nouvel état annoncé par OBS. On ne le réinterroge pas à ce moment-là : à l'arrêt,
    /// il se dit encore actif avec une durée nulle.
    /// </summary>
    public ObsOutput After(string? state, DateTime now) => state?.Replace("OBS_WEBSOCKET_OUTPUT_", "") switch
    {
        "STARTED" => new ObsOutput(true, false, TimeSpan.Zero, now),
        "PAUSED" when !Paused => this with { Active = true, Paused = true, Base = Elapsed(now) },
        "RESUMED" => this with { Active = true, Paused = false, Since = now },
        "STOPPED" => Off,
        _ => this, // démarrage ou arrêt en cours, reconnexion au serveur de diffusion
    };
}

/// <summary>État d'OBS à un instant donné. Les noms restent connus après une déconnexion, pour l'éditeur.</summary>
public sealed record ObsState
{
    public ObsStatus Status { get; init; }
    public IReadOnlyList<string> Scenes { get; init; } = [];
    public IReadOnlyList<string> AudioInputs { get; init; } = [];
    public string? CurrentScene { get; init; }
    public IReadOnlySet<string> Muted { get; init; } = new HashSet<string>();
    public ObsOutput Record { get; init; } = ObsOutput.Off;
    public ObsOutput Stream { get; init; } = ObsOutput.Off;
    public bool VirtualCam { get; init; }

    /// <summary>Processeur utilisé par OBS, en %.</summary>
    public double? Cpu { get; init; }

    /// <summary>Débit du direct en kbit/s, null hors direct ou avant la première mesure.</summary>
    public int? Kbps { get; init; }

    public bool IsConnected => Status == ObsStatus.Connected;
}

public sealed record ObsSettings
{
    public bool Enabled { get; init; }
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 4455;
    public string Password { get; init; } = "";
}

/// <summary>Garde la connexion à OBS, suit son état et exécute les actions des touches.</summary>
public sealed class ObsService : IObsController, IAsyncDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan StatsInterval = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();
    private readonly object _stateLock = new();
    private CancellationTokenSource _session = new(); // annulée quand les réglages changent
    private ObsSettings _settings = new();
    private volatile ObsState _state = new();
    private volatile ObsClient? _client;
    private Task? _loop;

    public ObsState State => _state;
    public event Action<ObsState>? StateChanged;
    public event Action<string>? Log;

    /// <summary>Applique les réglages ; la connexion en cours est refaite.</summary>
    public void Configure(ObsSettings settings)
    {
        lock (_lock)
        {
            if (_cts.IsCancellationRequested) return;
            _settings = settings;
            _session.Cancel();
            _session = new CancellationTokenSource();
            _loop ??= Task.Run(RunAsync);
        }
    }

    private async Task RunAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            ObsSettings settings;
            CancellationTokenSource linked;
            lock (_lock)
            {
                settings = _settings;
                linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, _session.Token);
            }
            using (linked)
            {
                var ct = linked.Token;
                try
                {
                    if (!settings.Enabled)
                    {
                        Disconnected(ObsStatus.Disabled);
                        await Task.Delay(Timeout.Infinite, ct);
                    }
                    if (_state.Status != ObsStatus.Searching) Disconnected(ObsStatus.Searching);
                    await RunSessionAsync(settings, ct);
                    Log?.Invoke("OBS : déconnecté");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    continue;
                }
                catch (ObsAuthenticationException)
                {
                    Log?.Invoke("OBS : mot de passe refusé, voir les réglages OBS");
                    Disconnected(ObsStatus.WrongPassword);
                    try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
                    continue;
                }
                catch (Exception e) when (e is WebSocketException or OperationCanceledException or TimeoutException
                                              or ObsException or IOException or JsonException or UriFormatException)
                {
                    // OBS fermé, ou serveur désactivé : on réessaie en silence
                    if (_state.IsConnected) Log?.Invoke($"OBS : connexion perdue ({e.Message})");
                }
                Disconnected(ObsStatus.Searching);
                try { await Task.Delay(RetryDelay, ct); } catch (OperationCanceledException) { }
            }
        }
    }

    private async Task RunSessionAsync(ObsSettings settings, CancellationToken ct)
    {
        ObsClient client;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(ConnectTimeout);
            client = await ObsClient.ConnectAsync(settings.Host, settings.Port, settings.Password, timeout.Token);
        }
        using (client)
        {
            // Les événements passent par une file : les traiter demande parfois d'interroger OBS
            var events = Channel.CreateUnbounded<(string Type, JsonElement Data)>();
            var listening = client.ListenAsync((type, data) => events.Writer.TryWrite((type, data)), ct)
                .ContinueWith(t => events.Writer.TryComplete(t.Exception?.InnerException), TaskScheduler.Default);

            await RefreshAsync(client, ct);
            _client = client;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var stats = PollStatsAsync(client, stop.Token);
            try
            {
                Log?.Invoke($"OBS : connecté ({_state.Scenes.Count} scènes)");
                await foreach (var (type, data) in events.Reader.ReadAllAsync(ct)) await OnEventAsync(client, type, data, ct);
            }
            finally
            {
                _client = null;
                await stop.CancelAsync();
                await stats;
            }
            await listening;
        }
    }

    private async Task OnEventAsync(ObsClient client, string type, JsonElement data, CancellationToken ct)
    {
        switch (type)
        {
            case "CurrentProgramSceneChanged":
                var scene = data.GetProperty("sceneName").GetString();
                Change(s => s with { CurrentScene = scene });
                break;
            case "InputMuteStateChanged":
                var input = data.GetProperty("inputName").GetString()!;
                bool isMuted = data.GetProperty("inputMuted").GetBoolean();
                Change(s =>
                {
                    var muted = s.Muted.ToHashSet();
                    if (isMuted) muted.Add(input);
                    else muted.Remove(input);
                    return s with { Muted = muted };
                });
                break;
            case "RecordStateChanged":
                var record = OutputState(data);
                Change(s => s with { Record = s.Record.After(record, DateTime.UtcNow) });
                break;
            case "StreamStateChanged":
                var stream = OutputState(data);
                Change(s => s with { Stream = s.Stream.After(stream, DateTime.UtcNow), Kbps = null });
                break;
            case "VirtualcamStateChanged":
                bool virtualCam = data.GetProperty("outputActive").GetBoolean();
                Change(s => s with { VirtualCam = virtualCam });
                break;
            case "SceneListChanged" or "SceneNameChanged" or "SceneCreated" or "SceneRemoved" or "InputCreated"
                or "InputRemoved" or "InputNameChanged" or "CurrentSceneCollectionChanged":
                await RefreshAsync(client, ct);
                break;
        }
    }

    /// <summary>Processeur et débit, que le dock « Statistiques » d'OBS affiche aussi. OBS ne les annonce pas : on les demande.</summary>
    private async Task PollStatsAsync(ObsClient client, CancellationToken ct)
    {
        (double Bytes, DateTime At)? last = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var stats = await client.RequestAsync("GetStats", ct: ct);
                double cpu = stats.GetProperty("cpuUsage").GetDouble();
                int? kbps = null;
                if (_state.Stream.Active)
                {
                    var stream = await client.RequestAsync("GetStreamStatus", ct: ct);
                    double bytes = stream.GetProperty("outputBytes").GetDouble();
                    var now = DateTime.UtcNow;
                    if (last is { } l && bytes >= l.Bytes && now > l.At)
                        kbps = (int)Math.Round((bytes - l.Bytes) * 8 / 1000 / (now - l.At).TotalSeconds);
                    last = (bytes, now);
                }
                else
                {
                    last = null;
                }
                Change(s => s with { Cpu = cpu, Kbps = kbps ?? (s.Stream.Active ? s.Kbps : null) });
                await Task.Delay(StatsInterval, ct);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObsException or WebSocketException or TimeoutException
                                      or IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // fin de session : la boucle principale s'en occupe
        }
    }

    private static string? OutputState(JsonElement data) => data.GetProperty("outputState").GetString();

    /// <summary>Relit tout. Pendant un changement de collection de scènes, OBS répond « pas prêt » : on insiste.</summary>
    private async Task RefreshAsync(ObsClient client, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var fresh = await ReadStateAsync(client, ct);
                Change(s => fresh with { Cpu = s.Cpu, Kbps = s.Kbps });
                return;
            }
            catch (ObsException e) when (e.Code == ObsException.NotReady && attempt < 20)
            {
                await Task.Delay(250, ct);
            }
        }
    }

    private static async Task<ObsState> ReadStateAsync(ObsClient client, CancellationToken ct)
    {
        var scenes = await client.RequestAsync("GetSceneList", ct: ct);
        var inputs = await client.RequestAsync("GetInputList", ct: ct);

        var audio = new List<string>();
        var muted = new HashSet<string>();
        foreach (var input in inputs.GetProperty("inputs").EnumerateArray())
        {
            var name = input.GetProperty("inputName").GetString()!;
            try
            {
                var mute = await client.RequestAsync("GetInputMute", new JsonObject { ["inputName"] = name }, ct);
                audio.Add(name);
                if (mute.GetProperty("inputMuted").GetBoolean()) muted.Add(name);
            }
            catch (ObsException e) when (e.Code != ObsException.NotReady)
            {
                // source sans son (image, texte…)
            }
        }

        return new ObsState
        {
            Status = ObsStatus.Connected,
            // OBS donne les scènes de bas en haut
            Scenes = scenes.GetProperty("scenes").EnumerateArray().Select(s => s.GetProperty("sceneName").GetString()!).Reverse().ToList(),
            CurrentScene = scenes.GetProperty("currentProgramSceneName").GetString(),
            AudioInputs = audio.Order(StringComparer.CurrentCultureIgnoreCase).ToList(),
            Muted = muted,
            Record = await OutputAsync(client, "GetRecordStatus", ct),
            Stream = await OutputAsync(client, "GetStreamStatus", ct),
            VirtualCam = await VirtualCamAsync(client, ct),
        };
    }

    private static async Task<ObsOutput> OutputAsync(ObsClient client, string request, CancellationToken ct)
    {
        var status = await client.RequestAsync(request, ct: ct);
        if (!status.GetProperty("outputActive").GetBoolean()) return ObsOutput.Off;
        bool paused = status.TryGetProperty("outputPaused", out var p) && p.GetBoolean();
        return new ObsOutput(true, paused, TimeSpan.FromMilliseconds(status.GetProperty("outputDuration").GetDouble()), DateTime.UtcNow);
    }

    private static async Task<bool> VirtualCamAsync(ObsClient client, CancellationToken ct)
    {
        try
        {
            return (await client.RequestAsync("GetVirtualCamStatus", ct: ct)).GetProperty("outputActive").GetBoolean();
        }
        catch (ObsException e) when (e.Code != ObsException.NotReady)
        {
            return false; // caméra virtuelle non installée
        }
    }

    public async Task RunAsync(ObsAction action)
    {
        if (_client is not { } client)
            throw new InvalidOperationException(_state.Status switch
            {
                ObsStatus.Disabled => "la liaison avec OBS n'est pas activée",
                ObsStatus.WrongPassword => "mot de passe refusé par OBS",
                _ => "OBS n'est pas ouvert, ou son serveur WebSocket est désactivé",
            });

        var (request, data) = action.Command switch
        {
            ObsCommand.Scene => ("SetCurrentProgramScene", new JsonObject { ["sceneName"] = action.Target }),
            ObsCommand.Mute => ("ToggleInputMute", new JsonObject { ["inputName"] = action.Target }),
            ObsCommand.Record => ("ToggleRecord", null),
            ObsCommand.RecordPause => ("ToggleRecordPause", null),
            ObsCommand.Stream => ("ToggleStream", null),
            ObsCommand.VirtualCam => ("ToggleVirtualCam", (JsonObject?)null),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        try
        {
            await client.RequestAsync(request, data);
        }
        catch (ObsException e) when (e.Code == ObsException.NotFound)
        {
            throw new InvalidOperationException($"« {action.Target} » n'existe plus dans OBS", e);
        }
    }

    private void Disconnected(ObsStatus status) =>
        Update(new ObsState { Status = status, Scenes = _state.Scenes, AudioInputs = _state.AudioInputs });

    private void Update(ObsState state) => Change(_ => state);

    // Les statistiques arrivent en parallèle des événements : chaque changement part du dernier état
    private void Change(Func<ObsState, ObsState> change)
    {
        ObsState state;
        lock (_stateLock)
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
