using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EspDeck.Core.Profiles;
using EspDeck.Core.Twitch;

namespace EspDeck.Core.Tests;

public sealed class TwitchActionsTests
{
    private static readonly TwitchEndpoints Fake = new(
        new Uri("https://id.test/oauth2/"), new Uri("https://api.test/helix/"), new Uri("ws://127.0.0.1:9/ws"));

    private sealed class FakeHelix : HttpMessageHandler
    {
        public string[] Scopes = TwitchApi.Scopes.Split(' ');
        public bool Live = true;
        public bool AdCooldown;
        public string? ChatDrop;
        public List<(string Request, JsonNode? Body)> Calls = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var text = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var body = text.StartsWith('{') ? JsonNode.Parse(text) : null;
            lock (Calls) Calls.Add(($"{request.Method} {path}{request.RequestUri.Query}", body));
            return (request.Method.Method, path) switch
            {
                (_, "/oauth2/validate") => Json(HttpStatusCode.OK, new { user_id = "1234", login = "sosmika", scopes = Scopes }),
                (_, "/helix/streams") => Json(HttpStatusCode.OK, new { data = Array.Empty<object>() }),
                (_, "/helix/channels/followers") => Json(HttpStatusCode.OK, new { data = Array.Empty<object>() }),
                ("POST", "/helix/streams/markers") => Live ? Json(HttpStatusCode.OK, new { data = new[] { new { id = "m1" } } })
                    : Json(HttpStatusCode.NotFound, new { message = "The user in the user_id field is not streaming live." }),
                ("POST", "/helix/clips") => Live ? Json(HttpStatusCode.Accepted, new { data = new[] { new { id = "AwkwardHelplessSalamander", edit_url = "x" } } })
                    : Json(HttpStatusCode.NotFound, new { message = "must be broadcasting live" }),
                ("POST", "/helix/chat/messages") => Json(HttpStatusCode.OK, new
                {
                    data = new[] { new { message_id = "c1", is_sent = ChatDrop is null,
                                         drop_reason = ChatDrop is null ? null : new { code = ChatDrop, message = "dropped" } } },
                }),
                ("POST", "/helix/channels/commercial") => AdCooldown
                    ? Json(HttpStatusCode.TooManyRequests, new { message = "cooldown" })
                    : Json(HttpStatusCode.OK, new { data = new[] { new { length = 60, message = "", retry_after = 480 } } }),
                ("GET", "/helix/games") => request.RequestUri.Query.Contains("Just%20Chatting")
                    ? Json(HttpStatusCode.OK, new { data = new[] { new { id = "509658", name = "Just Chatting" } } })
                    : Json(HttpStatusCode.OK, new { data = Array.Empty<object>() }),
                ("GET", "/helix/search/categories") => Json(HttpStatusCode.OK, new
                {
                    data = new[] { new { id = "27471", name = "Minecraft" }, new { id = "1", name = "Minecraft Dungeons" } },
                }),
                ("PATCH", "/helix/channels") => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => Json(HttpStatusCode.NotFound, new { message = "inconnu" }),
            };
        }

        private static HttpResponseMessage Json(HttpStatusCode code, object body) =>
            new(code) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

        public (string Request, JsonNode? Body) Last(string prefix)
        {
            lock (Calls) return Calls.Last(c => c.Request.StartsWith(prefix));
        }
    }

    private static async Task<TwitchService> Linked(FakeHelix helix, List<string>? log = null)
    {
        var settings = new TwitchSettings("access-1", "refresh-1");
        var service = new TwitchService(new HttpClient(helix), "client", () => settings, s => settings = s, Fake)
        {
            Interval = TimeSpan.FromSeconds(30),
        };
        if (log is not null) service.Log += m => { lock (log) log.Add(m); };
        service.Start();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!service.State.IsLinked)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"état : {service.State}");
            await Task.Delay(20);
        }
        return service;
    }

    [Fact]
    public async Task OldLink_AsksToRelink_BeforeAnyAction()
    {
        var helix = new FakeHelix { Scopes = TwitchApi.ReadScopes.Split(' ') };
        await using var service = await Linked(helix);
        Assert.True(service.State.NeedsRelink);

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(new TwitchAction(TwitchCommand.Marker)));
        Assert.Contains("reliez de nouveau", e.Message);
        Assert.DoesNotContain(helix.Calls, c => c.Request.Contains("markers"));
        Assert.Contains("channel:manage:broadcast", TwitchApi.Scopes);
    }

    [Fact]
    public async Task Marker_Clip_Chat_Ad_AreSentToTwitch()
    {
        var helix = new FakeHelix();
        var log = new List<string>();
        await using var service = await Linked(helix, log);
        Assert.False(service.State.NeedsRelink);

        await service.RunAsync(new TwitchAction(TwitchCommand.Marker, "  Gros moment "));
        var marker = helix.Last("POST /helix/streams/markers").Body!;
        Assert.Equal("1234", marker["user_id"]!.GetValue<string>());
        Assert.Equal("Gros moment", marker["description"]!.GetValue<string>());

        await service.RunAsync(new TwitchAction(TwitchCommand.Clip));
        Assert.Equal("POST /helix/clips?broadcaster_id=1234", helix.Last("POST /helix/clips").Request);
        Assert.Equal("https://clips.twitch.tv/AwkwardHelplessSalamander", service.LastClip);

        await service.RunAsync(new TwitchAction(TwitchCommand.Chat, "Merci pour le follow !"));
        var chat = helix.Last("POST /helix/chat/messages").Body!;
        Assert.Equal("Merci pour le follow !", chat["message"]!.GetValue<string>());
        Assert.Equal("1234", chat["sender_id"]!.GetValue<string>());

        await service.RunAsync(new TwitchAction(TwitchCommand.Ad, Seconds: 60));
        Assert.Equal(60, helix.Last("POST /helix/channels/commercial").Body!["length"]!.GetValue<int>());
        lock (log) Assert.Contains("Twitch : pub de 60 s lancée, prochaine possible dans 8 min", log);
    }

    [Fact]
    public async Task Refusals_AreExplained()
    {
        var helix = new FakeHelix { Live = false, AdCooldown = true, ChatDrop = "msg_duplicate" };
        await using var service = await Linked(helix);

        Assert.Equal("vous n'êtes pas en direct",
            (await Assert.ThrowsAsync<TwitchActionException>(() => service.RunAsync(new TwitchAction(TwitchCommand.Marker)))).Message);
        Assert.Equal("vous n'êtes pas en direct",
            (await Assert.ThrowsAsync<TwitchActionException>(() => service.RunAsync(new TwitchAction(TwitchCommand.Clip)))).Message);
        Assert.Contains("identique",
            (await Assert.ThrowsAsync<TwitchActionException>(() => service.RunAsync(new TwitchAction(TwitchCommand.Chat, "salut")))).Message);
        Assert.Contains("attendez",
            (await Assert.ThrowsAsync<TwitchActionException>(() => service.RunAsync(new TwitchAction(TwitchCommand.Ad, Seconds: 30)))).Message);
    }

    [Fact]
    public async Task Channel_FindsTheCategory_ThenChangesTitleAndCategory()
    {
        var helix = new FakeHelix();
        await using var service = await Linked(helix);

        await service.RunAsync(new TwitchAction(TwitchCommand.Channel, "Soirée détente", "Just Chatting"));
        var (request, body) = helix.Last("PATCH /helix/channels");
        Assert.Equal("PATCH /helix/channels?broadcaster_id=1234", request);
        Assert.Equal("Soirée détente", body!["title"]!.GetValue<string>());
        Assert.Equal("509658", body["game_id"]!.GetValue<string>());

        // Nom saisi sans la bonne casse : retrouvé par la recherche
        await service.RunAsync(new TwitchAction(TwitchCommand.Channel, Category: "minecraft"));
        body = helix.Last("PATCH /helix/channels").Body!;
        Assert.Equal("27471", body["game_id"]!.GetValue<string>());
        Assert.Null(body["title"]);

        var e = await Assert.ThrowsAsync<TwitchActionException>(() => service.RunAsync(new TwitchAction(TwitchCommand.Channel, Category: "Jeu qui n'existe pas")));
        Assert.Contains("introuvable", e.Message);

        Assert.Equal(["Minecraft", "Minecraft Dungeons"], await service.SearchCategoriesAsync("mine", CancellationToken.None));
    }

    [Fact]
    public async Task NotLinked_SaysWhereToLink()
    {
        var settings = new TwitchSettings();
        await using var service = new TwitchService(new HttpClient(new FakeHelix()), "client", () => settings, s => settings = s, Fake);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(new TwitchAction(TwitchCommand.Clip)));
        Assert.Contains("pas relié", e.Message);
    }

    [Fact]
    public void TwitchAction_SurvivesTheProfileFile()
    {
        var action = new TwitchAction(TwitchCommand.Channel, "Titre", "Just Chatting");
        var profile = new Profile { Pages = [new PageDef { Id = "p", Buttons = [new ButtonDef { Id = "b", Action = action }] }] };
        var json = ProfileStore.Serialize(profile);
        Assert.Contains("\"twitch\"", json);
        Assert.Equal(action, ProfileStore.Deserialize(json).Pages[0].Buttons[0].Action);
    }
}
