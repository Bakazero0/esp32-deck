using System.Net;
using System.Text.Json;
using EspDeck.Core.Diagnostics;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Tests;

public sealed class UsageTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("espdeck-usage-").FullName;
    private readonly List<UsageSignal> _sent = [];
    private DateTime _now = new(2027, 1, 10, 9, 0, 0, DateTimeKind.Utc);
    private bool _online = true;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private (UsageReporter Reporter, SettingsStore Store) Create()
    {
        var store = new SettingsStore(_folder);
        var reporter = new UsageReporter(store.LoadUsage, store.SaveUsage, (signal, _) =>
        {
            if (_online) _sent.Add(signal);
            return Task.FromResult(_online);
        }, () => _now);
        return (reporter, store);
    }

    [Fact]
    public async Task NothingLeavesWithoutConsent()
    {
        var (reporter, _) = Create();
        Assert.Null(reporter.Consent); // la question n'a pas encore été posée
        Assert.False(await reporter.TickAsync("0.9.3", "0.6.0"));

        reporter.SetConsent(false);
        Assert.False(reporter.Consent);
        Assert.False(await reporter.TickAsync("0.9.3", "0.6.0"));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task OncePerDay_AgainWhenTheBoardShowsUp()
    {
        var (reporter, store) = Create();
        reporter.SetConsent(true);
        var id = store.LoadUsage().Id;
        Assert.True(Guid.TryParse(id, out _));

        Assert.True(await reporter.TickAsync("0.9.3", null));   // carte pas encore branchée
        Assert.False(await reporter.TickAsync("0.9.3", null));  // déjà parti aujourd'hui
        Assert.True(await reporter.TickAsync("0.9.3", "0.6.0")); // la carte est arrivée : on complète
        Assert.False(await reporter.TickAsync("0.9.3", "0.6.0"));

        _now = _now.AddDays(1);
        Assert.True(await reporter.TickAsync("0.9.3", "0.6.0"));

        Assert.Equal(3, _sent.Count);
        Assert.All(_sent, s => Assert.Equal(id, s.Id)); // même installation d'un jour à l'autre
        Assert.Null(_sent[0].Fw);
        Assert.Equal("0.6.0", _sent[1].Fw);
        Assert.StartsWith("Windows", _sent[0].Os);
    }

    [Fact]
    public async Task OfflineTriesAgainLater()
    {
        var (reporter, store) = Create();
        reporter.SetConsent(true);
        _online = false;
        Assert.False(await reporter.TickAsync("0.9.3", null));
        Assert.Null(store.LoadUsage().LastDay);
        _online = true;
        Assert.True(await reporter.TickAsync("0.9.3", null));
        Assert.Equal("2027-01-10", store.LoadUsage().LastDay);
    }

    [Fact]
    public async Task RefusingForgetsTheNumber()
    {
        var (reporter, store) = Create();
        reporter.SetConsent(true);
        var first = store.LoadUsage().Id;
        await reporter.TickAsync("0.9.3", null);

        reporter.SetConsent(false);
        Assert.Equal(new UsageSettings(Consent: false), store.LoadUsage());

        reporter.SetConsent(true); // nouvel accord : nouveau numéro, sans lien avec l'ancien
        Assert.NotEqual(first, store.LoadUsage().Id);
        Assert.True(await reporter.TickAsync("0.9.3", null)); // l'envoi du jour n'est plus marqué
    }

    [Fact]
    public async Task ChoiceSurvivesARestart_AndKeepsOtherSettings()
    {
        var (reporter, store) = Create();
        store.SaveObs(new Obs.ObsSettings { Enabled = true, Port = 4460 });
        reporter.SetConsent(true);
        await reporter.TickAsync("0.9.3", null);

        var (again, store2) = Create();
        Assert.True(again.Consent);
        Assert.Equal(4460, store2.LoadObs().Port);
        Assert.False(await again.TickAsync("0.9.3", null)); // déjà parti aujourd'hui, même après redémarrage
    }

    private sealed class FakeRelay(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status);
        }
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("pas de réseau");
    }

    [Fact]
    public async Task TheSignalHoldsOnlyTheNumberAndVersions()
    {
        var relay = new FakeRelay(HttpStatusCode.NoContent);
        var signal = new UsageSignal("a1b2c3d4-0000-4000-8000-000000000001", "0.9.3", "Windows 11", null);

        Assert.True(await UsageSender.SendAsync(new HttpClient(relay), signal, "https://relais.test/signal"));

        Assert.Equal(HttpMethod.Post, relay.Request!.Method);
        using var json = JsonDocument.Parse(relay.Body!);
        var names = json.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(["id", "app", "os"], names); // pas de firmware sans carte, et rien d'autre
    }

    [Fact]
    public async Task ServerTroubleIsNotACrash()
    {
        var signal = new UsageSignal("a1b2c3d4-0000-4000-8000-000000000001", "0.9.3", "Windows 11", "0.6.0");
        Assert.False(await UsageSender.SendAsync(new HttpClient(new FakeRelay(HttpStatusCode.TooManyRequests)), signal, "https://relais.test/signal"));
        Assert.False(await UsageSender.SendAsync(new HttpClient(new Unreachable()), signal, "https://relais.test/signal"));
        Assert.Equal("https://deck.fevaldes.fr/signal", UsageSender.DefaultUrl);
    }
}
