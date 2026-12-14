using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EspDeck.Core.Actions;
using EspDeck.Core.Obs;
using EspDeck.Core.Profiles;
using EspDeck.Core.Sync;

namespace EspDeck.Core.Tests;

/// <summary>Serveur obs-websocket 5 réduit à ce dont on se sert.</summary>
internal sealed class FakeObs : IAsyncDisposable
{
    private const string Salt = "sel", Challenge = "defi";
    private readonly HttpListener _http = new();
    private readonly string _password;
    private readonly Task _loop;
    private readonly SemaphoreSlim _sending = new(1);
    private WebSocket? _socket;
    private bool _hasRecorded, _paused;

    public int Port { get; }
    public string Scene { get; private set; } = "Jeu";
    public bool MicMuted { get; private set; }
    public bool Recording { get; private set; }
    public int NotReadyAnswers { get; set; }

    public FakeObs(string password, int port = 0)
    {
        _password = password;
        Port = port != 0 ? port : FreePort();
        _http.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _http.Start();
        _loop = Task.Run(AcceptAsync);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task AcceptAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try { context = await _http.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            try { await ServeAsync((await context.AcceptWebSocketAsync(null)).WebSocket); }
            catch (Exception e) when (e is WebSocketException or ObjectDisposedException or HttpListenerException) { }
        }
    }

    private async Task ServeAsync(WebSocket socket)
    {
        await SendAsync(socket, 0, new JsonObject
        {
            ["obsWebSocketVersion"] = "5.5.0", ["rpcVersion"] = 1,
            ["authentication"] = new JsonObject { ["challenge"] = Challenge, ["salt"] = Salt },
        });
        var identify = (await ReceiveAsync(socket))!["d"]!;
        if ((string?)identify["authentication"] != ObsClient.Authenticate(_password, Salt, Challenge))
        {
            await socket.CloseAsync((WebSocketCloseStatus)4009, "Authentication failed.", default);
            return;
        }
        await SendAsync(socket, 2, new JsonObject { ["negotiatedRpcVersion"] = 1 });
        _socket = socket;
        while (await ReceiveAsync(socket) is { } message) await AnswerAsync(socket, message["d"]!);
    }

    private async Task AnswerAsync(WebSocket socket, JsonNode request)
    {
        var type = (string)request["requestType"]!;
        var data = request["requestData"];
        JsonObject? result = null, eventData = null;
        string? eventType = null;
        int code = 100;

        if (NotReadyAnswers > 0)
        {
            NotReadyAnswers--;
            code = ObsException.NotReady;
        }
        else switch (type)
        {
            case "GetSceneList":
                result = new() { ["currentProgramSceneName"] = Scene, ["scenes"] = new JsonArray(
                    new JsonObject { ["sceneName"] = "Pause" }, new JsonObject { ["sceneName"] = "Jeu" }) };
                break;
            case "GetInputList":
                result = new() { ["inputs"] = new JsonArray(
                    new JsonObject { ["inputName"] = "Micro" }, new JsonObject { ["inputName"] = "Logo" }) };
                break;
            case "GetInputMute" when (string?)data!["inputName"] == "Micro":
                result = new() { ["inputMuted"] = MicMuted };
                break;
            case "GetInputMute":
                code = 604; // pas de son
                break;
            case "GetRecordStatus":
                // Comme OBS : juste après l'arrêt, il se dit encore actif avec une durée nulle
                result = new() { ["outputActive"] = Recording || _hasRecorded, ["outputPaused"] = false, ["outputDuration"] = Recording ? 65000 : 0 };
                break;
            case "GetStreamStatus":
                result = new() { ["outputActive"] = false, ["outputDuration"] = 0 };
                break;
            case "GetVirtualCamStatus":
                code = 604; // caméra virtuelle non installée
                break;
            case "SetCurrentProgramScene" when (string?)data!["sceneName"] is "Jeu" or "Pause":
                Scene = (string)data["sceneName"]!;
                (eventType, eventData) = ("CurrentProgramSceneChanged", new() { ["sceneName"] = Scene });
                break;
            case "ToggleInputMute":
                MicMuted = !MicMuted;
                (eventType, eventData) = ("InputMuteStateChanged", new() { ["inputName"] = "Micro", ["inputMuted"] = MicMuted });
                break;
            case "ToggleRecord":
                Recording = !Recording;
                _hasRecorded = true;
                if (!Recording) await SendAsync(socket, 5, RecordEvent("STOPPING"));
                (eventType, eventData) = ("RecordStateChanged", (JsonObject)RecordEvent(Recording ? "STARTED" : "STOPPED")["eventData"]!.DeepClone());
                break;
            case "ToggleRecordPause":
                _paused = !_paused;
                (eventType, eventData) = ("RecordStateChanged", (JsonObject)RecordEvent(_paused ? "PAUSED" : "RESUMED")["eventData"]!.DeepClone());
                break;
            default:
                code = ObsException.NotFound;
                break;
        }

        // Comme OBS, l'événement peut arriver avant la réponse
        if (eventType is not null) await SendAsync(socket, 5, new JsonObject { ["eventType"] = eventType, ["eventData"] = eventData });
        await SendAsync(socket, 7, new JsonObject
        {
            ["requestType"] = type, ["requestId"] = (string)request["requestId"]!,
            ["requestStatus"] = new JsonObject { ["result"] = code == 100, ["code"] = code },
            ["responseData"] = result,
        });
    }

    private static JsonObject RecordEvent(string state) => new()
    {
        ["eventType"] = "RecordStateChanged",
        ["eventData"] = new JsonObject { ["outputActive"] = state is "STARTED" or "RESUMED", ["outputState"] = "OBS_WEBSOCKET_OUTPUT_" + state },
    };

    private async Task SendAsync(WebSocket socket, int op, JsonObject data)
    {
        await _sending.WaitAsync();
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(new JsonObject { ["op"] = op, ["d"] = data }.ToJsonString()),
                WebSocketMessageType.Text, true, default);
        }
        finally { _sending.Release(); }
    }

    private static async Task<JsonNode?> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[65536];
        var result = await socket.ReceiveAsync(buffer, default);
        return result.MessageType == WebSocketMessageType.Close ? null : JsonNode.Parse(buffer.AsSpan(0, result.Count));
    }

    public async ValueTask DisposeAsync()
    {
        _socket?.Abort();
        _http.Close();
        await _loop;
    }
}

public sealed class ObsTests : IAsyncLifetime
{
    private readonly ObsService _obs = new();

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _obs.DisposeAsync();

    private static ObsSettings Settings(FakeObs server, string password = "secret") =>
        new() { Enabled = true, Port = server.Port, Password = password };

    private async Task<ObsState> WaitFor(Func<ObsState, bool> condition, int seconds = 10)
    {
        for (int i = 0; i < seconds * 50; i++)
        {
            if (_obs.State is var state && condition(state)) return state;
            await Task.Delay(20);
        }
        throw new TimeoutException($"état d'OBS inattendu : {_obs.State}");
    }

    [Fact]
    public void Authentication_FollowsProtocol()
    {
        // Valeurs calculées à part : base64(sha256(base64(sha256("motdepasse" + "sel")) + "defi"))
        Assert.Equal("Q8n8qZkkJ5Y4EqWkgQAOqdeSd2PaYBrVYN65qsqzgS8=", ObsClient.Authenticate("motdepasse", "sel", "defi"));
    }

    [Fact]
    public async Task Connects_ReadsState_AndFollowsActions()
    {
        await using var server = new FakeObs("secret");
        _obs.Configure(Settings(server));

        var state = await WaitFor(s => s.IsConnected);
        Assert.Equal(["Jeu", "Pause"], state.Scenes);
        Assert.Equal(["Micro"], state.AudioInputs);
        Assert.Equal("Jeu", state.CurrentScene);

        await _obs.RunAsync(new ObsAction(ObsCommand.Scene, "Pause"));
        await WaitFor(s => s.CurrentScene == "Pause");
        await _obs.RunAsync(new ObsAction(ObsCommand.Mute, "Micro"));
        await WaitFor(s => s.Muted.Contains("Micro"));
        await _obs.RunAsync(new ObsAction(ObsCommand.Record));
        await WaitFor(s => s.Record.Active);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _obs.RunAsync(new ObsAction(ObsCommand.Scene, "Absente")));
        Assert.Contains("Absente", error.Message);
    }

    [Fact]
    public async Task Record_PausesAndStops()
    {
        await using var server = new FakeObs("secret");
        _obs.Configure(Settings(server));
        await WaitFor(s => s.IsConnected);

        await _obs.RunAsync(new ObsAction(ObsCommand.Record));
        await WaitFor(s => s.Record is { Active: true, Paused: false });
        await Task.Delay(100);
        await _obs.RunAsync(new ObsAction(ObsCommand.RecordPause));
        var paused = (await WaitFor(s => s.Record.Paused)).Record;
        Assert.InRange(paused.Elapsed(DateTime.UtcNow.AddHours(1)).TotalSeconds, 0.05, 5); // figé

        await _obs.RunAsync(new ObsAction(ObsCommand.RecordPause));
        var resumed = (await WaitFor(s => !s.Record.Paused)).Record;
        Assert.True(resumed.Elapsed(DateTime.UtcNow) >= paused.Base);

        await _obs.RunAsync(new ObsAction(ObsCommand.Record));
        await WaitFor(s => !s.Record.Active, 3);
        await Task.Delay(200);
        Assert.False(_obs.State.Record.Active);
    }

    [Fact]
    public async Task WrongPassword_IsReported_ThenFixed()
    {
        await using var server = new FakeObs("secret");
        _obs.Configure(Settings(server, "faux"));
        await WaitFor(s => s.Status == ObsStatus.WrongPassword);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _obs.RunAsync(new ObsAction(ObsCommand.Record)));

        _obs.Configure(Settings(server));
        await WaitFor(s => s.IsConnected);
    }

    [Fact]
    public async Task Reconnects_WhenObsRestarts_AndKeepsNames()
    {
        var server = new FakeObs("secret");
        _obs.Configure(Settings(server));
        await WaitFor(s => s.IsConnected);

        await server.DisposeAsync();
        var lost = await WaitFor(s => s.Status == ObsStatus.Searching);
        Assert.Equal(["Jeu", "Pause"], lost.Scenes);

        await using var again = new FakeObs("secret", server.Port);
        await WaitFor(s => s.IsConnected, 20);

        _obs.Configure(Settings(again) with { Enabled = false });
        await WaitFor(s => s.Status == ObsStatus.Disabled);
    }

    [Fact]
    public async Task WaitsForObsToBeReady()
    {
        await using var server = new FakeObs("secret") { NotReadyAnswers = 3 };
        _obs.Configure(Settings(server));
        await WaitFor(s => s.IsConnected);
    }

    [Fact]
    public void Looks_FollowObsState()
    {
        ButtonDef Button(string id, ObsCommand command, string? target = null, string icon = "builtin:mic") =>
            new() { Id = id, Icon = icon, Action = new ObsAction(command, target) };
        var profile = new Profile
        {
            Pages = [new PageDef { Id = "p", Buttons =
            [
                Button("jeu", ObsCommand.Scene, "Jeu"), Button("pause", ObsCommand.Scene, "Pause"),
                Button("mic", ObsCommand.Mute, "Micro"), Button("rec", ObsCommand.Record), Button("live", ObsCommand.Stream),
            ] }],
        };
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var state = new ObsState
        {
            Status = ObsStatus.Connected, CurrentScene = "Jeu", Muted = new HashSet<string> { "Micro" },
            Record = new ObsOutput(true, false, TimeSpan.FromSeconds(50), now.AddSeconds(-12)),
        };

        Assert.Equal(new Dictionary<string, ButtonLook>
        {
            ["jeu"] = new("accent"), ["mic"] = new("alert", MutedIcon: true), ["rec"] = new("alert", "01:02"),
        }, ButtonLooks.Compute(profile, state, now));
        Assert.Empty(ButtonLooks.Compute(profile, state with { Status = ObsStatus.Searching }, now));
        Assert.Equal("1:02:03", ButtonLooks.Format(new TimeSpan(1, 2, 3)));

        var bundle = DeviceBundle.Build(profile);
        Assert.Contains(bundle.MutedIcons["mic"], bundle.Files.Keys);
        Assert.Single(bundle.MutedIcons);
    }

    [Fact]
    public void LocalConfig_ReadsPortAndPassword()
    {
        const string json = """{"auth_required":true,"server_enabled":false,"server_password":"abc","server_port":4460}""";
        Assert.Equal(new ObsLocalConfig(false, 4460, "abc"), ObsLocalConfig.Parse(json));
        Assert.Equal("", ObsLocalConfig.Parse(json.Replace("\"auth_required\":true", "\"auth_required\":false")).Password);
    }

    [Fact]
    public void Settings_RoundTrip_WithoutClearPassword()
    {
        var folder = Directory.CreateTempSubdirectory("espdeck-settings-").FullName;
        try
        {
            var store = new SettingsStore(folder);
            Assert.Equal(new ObsSettings(), store.LoadObs());

            var settings = new ObsSettings { Enabled = true, Port = 4460, Password = "très secret" };
            store.SaveObs(settings);
            Assert.Equal(settings, store.LoadObs());
            if (OperatingSystem.IsWindows())
            {
                var stored = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "settings.json")))
                    .RootElement.GetProperty("obsPassword").GetBytesFromBase64();
                Assert.DoesNotContain("secret", Encoding.UTF8.GetString(stored));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
