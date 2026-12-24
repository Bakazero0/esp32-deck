using System.Net;
using System.Text.Json;
using EspDeck.Core.Diagnostics;

namespace EspDeck.Core.Tests;

public sealed class FeedbackTests
{
    /// <summary>Relais simulé : garde la requête et répond le code demandé.</summary>
    private sealed class FakeRelay(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent("{\"id\":\"x\"}") };
        }
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("pas de réseau");
    }

    private static Feedback Bug(string? report = null) =>
        new(FeedbackKind.Bug, "  La touche OBS ne répond plus  ", " ami#1234 ", "0.9.2", "Windows 10", Report: report);

    [Fact]
    public async Task SendsWhatThePreviewShows()
    {
        var relay = new FakeRelay(HttpStatusCode.Created);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var feedback = Bug(report: $"12:00  Profil lu dans {home}\\profil.json");

        var result = await FeedbackSender.SendAsync(new HttpClient(relay), feedback, "https://relais.test/retours");

        Assert.True(result.Sent);
        Assert.Equal(HttpMethod.Post, relay.Request!.Method);
        Assert.Equal("https://relais.test/retours", relay.Request.RequestUri!.ToString());
        using var json = JsonDocument.Parse(relay.Body!);
        var root = json.RootElement;
        Assert.Equal("bug", root.GetProperty("type").GetString());
        Assert.Equal("La touche OBS ne répond plus", root.GetProperty("message").GetString());
        Assert.Equal("ami#1234", root.GetProperty("contact").GetString());
        Assert.Equal("0.9.2", root.GetProperty("app").GetString());
        Assert.False(root.TryGetProperty("title", out _)); // rien de vide ne part
        // Le dossier de la session Windows ne part pas
        Assert.DoesNotContain(home, root.GetProperty("report").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%", root.GetProperty("report").GetString());

        var preview = FeedbackSender.Preview(feedback);
        Assert.Contains("ami#1234", preview);
        Assert.Contains("La touche OBS ne répond plus", preview);
        Assert.Contains("%USERPROFILE%", preview);
        Assert.DoesNotContain(home, preview, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task IdeaWithoutContact()
    {
        var relay = new FakeRelay(HttpStatusCode.Created);
        await FeedbackSender.SendAsync(new HttpClient(relay), new Feedback(FeedbackKind.Idea, "Une page météo", "", "0.9.2", "Windows"), "https://relais.test/retours");
        using var json = JsonDocument.Parse(relay.Body!);
        Assert.Equal("idee", json.RootElement.GetProperty("type").GetString());
        Assert.False(json.RootElement.TryGetProperty("contact", out _));
        Assert.Contains("Contact : (aucun)", FeedbackSender.Preview(new Feedback(FeedbackKind.Idea, "x", null, "1", "W")));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "dans une heure")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "pleine")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "trop gros")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task ExplainsRefusals(HttpStatusCode status, string expected)
    {
        var result = await FeedbackSender.SendAsync(new HttpClient(new FakeRelay(status)), Bug(), "https://relais.test/retours");
        Assert.False(result.Sent);
        Assert.Contains(expected, result.Message);
    }

    [Fact]
    public async Task OfflineIsNotACrash()
    {
        var result = await FeedbackSender.SendAsync(new HttpClient(new Unreachable()), Bug(), "https://relais.test/retours");
        Assert.False(result.Sent);
        Assert.Contains("injoignable", result.Message);
    }

    [Fact]
    public void DefaultsToTheRelayOfTheProject() =>
        Assert.Equal("https://deck.fevaldes.fr/retours", FeedbackSender.DefaultUrl);
}
