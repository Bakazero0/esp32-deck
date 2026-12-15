using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EspDeck.Core.Obs;
using EspDeck.Core.Profiles;
using EspDeck.Core.Sync;
using EspDeck.Core.Twitch;

namespace EspDeck.Core.Tests;

public class StatsTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 20, 0, 0, DateTimeKind.Utc);

    private static ObsState Streaming(int? kbps) => new()
    {
        Status = ObsStatus.Connected,
        Stream = new ObsOutput(true, false, TimeSpan.FromMinutes(83), Now.AddSeconds(-5)),
        Cpu = 12.34,
        Kbps = kbps,
    };

    private static TwitchState Linked(int? viewers) => new()
    {
        Status = TwitchStatus.Linked, Login = "sosmika", Viewers = viewers, LastFollower = "Lucas", LastSub = null,
    };

    [Fact]
    public void Compute_WhileStreaming_FormatsValuesInFrench()
    {
        var stats = StatsBoard.Compute(Streaming(6012), Linked(1234), Now);

        Assert.Equal(("1:23:05", "alert"), (stats["time"].Value, stats["time"].Style));
        Assert.Equal("6\u00a0012\u00a0kb/s", stats["bitrate"].Value);
        Assert.Equal("12,3\u00a0%", stats["cpu"].Value);
        Assert.Equal("1\u00a0234", stats["viewers"].Value);
        Assert.Equal("Lucas", stats["follower"].Value);
        Assert.Equal(("—", "muted"), (stats["sub"].Value, stats["sub"].Style));
        // L'appareil n'a ni espace fine ni caractère hors Latin-1
        Assert.All(stats.Values, s => Assert.All(s.Value, c => Assert.True(c <= '\u00ff' || c == '—' || c == '…', $"{s.Id} : U+{(int)c:X4}")));
    }

    [Fact]
    public void Compute_Offline_SaysWhyEachValueIsMissing()
    {
        var stats = StatsBoard.Compute(new ObsState { Status = ObsStatus.Searching }, new TwitchState { Status = TwitchStatus.NotLinked }, Now);
        Assert.Equal("OBS fermé", stats["time"].Value);
        Assert.Equal("OBS fermé", stats["cpu"].Value);
        Assert.Equal("Twitch non relié", stats["viewers"].Value);
        Assert.All(stats.Values, s => Assert.Equal("muted", s.Style));

        var notLive = StatsBoard.Compute(new ObsState { Status = ObsStatus.Connected, Cpu = 3 }, Linked(null) with { SubsUnavailable = true }, Now);
        Assert.Equal("Hors ligne", notLive["time"].Value);
        Assert.Equal("—", notLive["bitrate"].Value);
        Assert.Equal("Hors ligne", notLive["viewers"].Value);
        Assert.Equal("Non disponible", notLive["sub"].Value);

        Assert.Equal("…", StatsBoard.Compute(Streaming(null), Linked(1), Now)["bitrate"].Value);
    }

    [Fact]
    public void DeviceBundle_StatsPage_CarriesNamesAndNoButtons()
    {
        var profile = DefaultProfile.Create();
        var page = profile.AddPage("Statistiques");
        page.Stats = StatsBoard.DefaultIds();
        page.Buttons.Add(new ButtonDef { Pos = 0, Id = "x", Label = "ignorée" });

        var config = JsonNode.Parse(DeviceBundle.Build(profile).Config)!;
        var sent = config["pages"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == page.Id)!;
        Assert.Empty(sent["buttons"]!.AsArray());
        Assert.Equal(["Temps de diffusion", "Débit", "Processeur (OBS)", "Spectateurs", "Dernier follow", "Dernier sub"],
            sent["stats"]!.AsArray().Select(s => s!["name"]!.GetValue<string>()));
        // Les pages de touches n'ont pas de champ "stats"
        Assert.Null(config["pages"]![0]!["stats"]);
    }

    [Fact]
    public void Readable_FallsBackToLogin_ForNamesTheDeviceCannotDraw()
    {
        Assert.Equal("Éloïse", TwitchApi.Readable("Éloïse", "eloise"));
        Assert.Equal("hanako", TwitchApi.Readable("花子", "hanako"));
        Assert.Equal("bob", TwitchApi.Readable(null, "bob"));
    }

    [Fact]
    public void SettingsStore_KeepsObsAndTwitchSeparately()
    {
        var folder = Directory.CreateTempSubdirectory("espdeck-settings").FullName;
        try
        {
            var store = new SettingsStore(folder);
            Assert.False(store.LoadTwitch().HasTokens); // pas de fichier

            store.SaveObs(new ObsSettings { Enabled = true, Port = 4466, Password = "secret-obs" });
            store.SaveTwitch(new TwitchSettings("access-1", "refresh-1", "Lucas"));
            Assert.Equal(4466, store.LoadObs().Port);
            Assert.Equal("secret-obs", store.LoadObs().Password);
            Assert.Equal(new TwitchSettings("access-1", "refresh-1", "Lucas"), store.LoadTwitch());

            var text = File.ReadAllText(Path.Combine(folder, "settings.json"));
            Assert.DoesNotContain("access-1", text); // jetons chiffrés
            Assert.DoesNotContain("refresh-1", text);

            store.SaveTwitch(new TwitchSettings());
            Assert.Equal("secret-obs", store.LoadObs().Password);
            Assert.False(store.LoadTwitch().HasTokens);

            // Fichier d'une version précédente, sans les champs Twitch
            File.WriteAllText(Path.Combine(folder, "settings.json"), """{"obsEnabled":true,"obsHost":"127.0.0.1","obsPort":4455,"obsPassword":""}""");
            Assert.Equal(new TwitchSettings(), store.LoadTwitch());
            Assert.True(store.LoadObs() is { Port: 4455 });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // --- Twitch simulé ---

    private sealed class FakeTwitch : HttpMessageHandler
    {
        public int PendingPolls = 2;
        public string ValidToken = "access-1";
        public int? Viewers = 42;
        public List<string> Requests = [];
        public bool RefreshRefused;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var form = request.Content is FormUrlEncodedContent f ? await f.ReadAsStringAsync(ct) : "";
            var auth = request.Headers.Authorization?.Parameter;
            lock (Requests) Requests.Add($"{request.Method} {path}{request.RequestUri.Query}");

            return path switch
            {
                "/oauth2/device" => Ok(new { device_code = "dev", user_code = "ABCD-EFGH", verification_uri = "https://www.twitch.tv/activate?device-code=ABCD-EFGH", interval = 0, expires_in = 60 }),
                "/oauth2/token" when form.Contains("device_code") => PendingPolls-- > 0
                    ? Status(HttpStatusCode.BadRequest, new { status = 400, message = "authorization_pending" })
                    : Ok(new { access_token = "access-1", refresh_token = "refresh-1" }),
                "/oauth2/token" when RefreshRefused => Status(HttpStatusCode.BadRequest, new { status = 400, message = "Invalid refresh token" }),
                "/oauth2/token" => Refresh(),
                _ when auth != ValidToken => Status(HttpStatusCode.Unauthorized, new { status = 401, message = "invalid access token" }),
                "/oauth2/validate" => Ok(new { user_id = "1234", login = "sosmika" }),
                "/helix/streams" => Ok(new { data = Viewers is { } v ? new object[] { new { viewer_count = v } } : [] }),
                "/helix/channels/followers" => Ok(new { total = 10, data = new[] { new { user_name = "花子", user_login = "hanako" } } }),
                _ => Status(HttpStatusCode.NotFound, new { message = "inconnu" }),
            };
        }

        private HttpResponseMessage Refresh()
        {
            ValidToken = "access-2";
            return Ok(new { access_token = "access-2", refresh_token = "refresh-2" });
        }

        private static HttpResponseMessage Ok(object body) => Status(HttpStatusCode.OK, body);

        private static HttpResponseMessage Status(HttpStatusCode code, object body) =>
            new(code) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }

    // EventSub injoignable : le service doit fonctionner sans
    private static readonly TwitchEndpoints Fake = new(
        new Uri("https://id.test/oauth2/"), new Uri("https://api.test/helix/"), new Uri("ws://127.0.0.1:9/ws"));

    private static async Task<TwitchState> WaitFor(TwitchService service, Func<TwitchState, bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition(service.State))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"état : {service.State}");
            await Task.Delay(20);
        }
        return service.State;
    }

    [Fact]
    public async Task Link_WaitsForBrowser_ThenReadsChannel()
    {
        var twitch = new FakeTwitch();
        TwitchSettings saved = new();
        await using var service = new TwitchService(new HttpClient(twitch), "client", () => saved, s => saved = s, Fake)
        {
            Interval = TimeSpan.FromMilliseconds(50),
        };
        service.Start();
        await WaitFor(service, s => s.Status == TwitchStatus.NotLinked);

        service.Link();
        var linking = await WaitFor(service, s => s.Status == TwitchStatus.Linking);
        Assert.Equal("ABCD-EFGH", linking.Code!.UserCode);

        var linked = await WaitFor(service, s => s is { IsLinked: true, Viewers: 42 });
        Assert.Equal("sosmika", linked.Login);
        Assert.Equal("hanako", linked.LastFollower);
        Assert.Equal(new TwitchSettings("access-1", "refresh-1"), saved);

        twitch.Viewers = null; // fin du direct
        await WaitFor(service, s => s is { IsLinked: true, Viewers: null });
    }

    [Fact]
    public async Task ExpiredToken_IsRefreshed_AndRefusedRefreshAsksToLinkAgain()
    {
        var twitch = new FakeTwitch { ValidToken = "access-new" };
        TwitchSettings saved = new("access-old", "refresh-old", "Max");
        await using var service = new TwitchService(new HttpClient(twitch), "client", () => saved, s => saved = s, Fake)
        {
            Interval = TimeSpan.FromMilliseconds(50),
        };
        service.Start();

        var linked = await WaitFor(service, s => s.IsLinked);
        Assert.Equal(new TwitchSettings("access-2", "refresh-2", "Max"), saved);
        Assert.Equal("Max", linked.LastSub); // retenu d'une session précédente

        // Compte qui a retiré l'autorisation sur twitch.tv
        twitch.ValidToken = "plus-rien";
        twitch.RefreshRefused = true;
        var lost = await WaitFor(service, s => s.Status == TwitchStatus.NotLinked);
        Assert.NotNull(lost.Error);
        Assert.False(saved.HasTokens);
        Assert.Equal("Max", saved.LastSub);
    }

    [Fact]
    public async Task Notifications_UpdateLastSubAndFollower()
    {
        TwitchSettings saved = new();
        await using var service = new TwitchService(new HttpClient(new FakeTwitch()), "client", () => saved, s => saved = s, Fake);

        service.OnNotification(JsonNode.Parse("""
            {"subscription":{"type":"channel.subscribe"},"event":{"user_name":"Zoé","user_login":"zoe","is_gift":true}}
            """)!);
        service.OnNotification(JsonNode.Parse("""
            {"subscription":{"type":"channel.follow"},"event":{"user_name":"Nina","user_login":"nina"}}
            """)!);

        Assert.Equal("Zoé", service.State.LastSub);
        Assert.Equal("Nina", service.State.LastFollower);
        Assert.Equal("Zoé", saved.LastSub);
    }

    [Fact]
    public async Task WithoutClientId_TwitchIsUnavailable()
    {
        await using var service = new TwitchService(new HttpClient(new FakeTwitch()), "", () => new(), _ => { }, Fake);
        service.Start();
        await WaitFor(service, s => s.Status == TwitchStatus.Unavailable);
        var stats = StatsBoard.Compute(new ObsState(), service.State, Now);
        Assert.Equal("Twitch non relié", stats["viewers"].Value);
    }
}
