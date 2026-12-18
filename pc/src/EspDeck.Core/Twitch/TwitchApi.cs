using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EspDeck.Core.Twitch;

/// <summary>Jeton refusé ou expiré, ou compte qui a retiré l'autorisation.</summary>
public sealed class TwitchAuthException(string message) : Exception(message);

/// <summary>Code à saisir sur twitch.tv/activate pour relier le compte.</summary>
public sealed record DeviceCode(string Code, string UserCode, string VerificationUri, int Interval, int ExpiresIn);

public sealed record TwitchTokens(string AccessToken, string RefreshToken);

/// <param name="Scopes">Autorisations données à ESP32 Deck lors de la liaison.</param>
public sealed record TwitchUser(string UserId, string Login, IReadOnlyList<string>? Scopes = null)
{
    /// <summary>Liaison faite avant les actions Twitch : il faut la refaire pour les autoriser.</summary>
    public bool NeedsRelink => TwitchApi.ActionScopes.Split(' ').Except(Scopes ?? []).Any();
}

/// <summary>Twitch a refusé une action (pas en direct, pub trop tôt…). Le message est fait pour l'utilisateur.</summary>
public sealed class TwitchActionException(string message) : Exception(message);

/// <summary>Personne qui vient de suivre ou de s'abonner. <paramref name="Name"/> est déjà lisible par l'appareil.</summary>
public sealed record TwitchPerson(string Name);

public sealed record TwitchEndpoints(Uri Id, Uri Helix, Uri EventSub)
{
    public static TwitchEndpoints Default { get; } = new(
        new Uri("https://id.twitch.tv/oauth2/"), new Uri("https://api.twitch.tv/helix/"), new Uri("wss://eventsub.wss.twitch.tv/ws"));
}

/// <summary>
/// Appels à Twitch. Le logiciel est un « client public » : pas de secret, le compte est relié
/// par un code à saisir dans le navigateur (Device Code Grant).
/// </summary>
public sealed class TwitchApi(HttpClient http, string clientId, TwitchEndpoints? endpoints = null)
{
    /// <summary>Lire les followers et les abonnements de sa propre chaîne.</summary>
    public const string ReadScopes = "moderator:read:followers channel:read:subscriptions";

    /// <summary>Actions des touches : marqueur, titre et catégorie ; clip ; message dans le chat ; pub.</summary>
    public const string ActionScopes = "channel:manage:broadcast clips:edit user:write:chat channel:edit:commercial";

    public const string Scopes = ReadScopes + " " + ActionScopes;

    public TwitchEndpoints Endpoints { get; } = endpoints ?? TwitchEndpoints.Default;

    public async Task<DeviceCode> StartDeviceAsync(CancellationToken ct)
    {
        using var response = await http.PostAsync(new Uri(Endpoints.Id, "device"), Form(("scopes", Scopes)), ct);
        var body = await ReadAsync(response, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Twitch a refusé la demande ({Message(body)})");
        return new DeviceCode(
            Str(body, "device_code"), Str(body, "user_code"), Str(body, "verification_uri"),
            body["interval"]?.GetValue<int>() ?? 5, body["expires_in"]?.GetValue<int>() ?? 1800);
    }

    /// <summary>Null tant que le code n'a pas été validé dans le navigateur.</summary>
    /// <exception cref="TwitchAuthException">Code expiré ou refusé.</exception>
    public async Task<TwitchTokens?> PollDeviceAsync(DeviceCode code, CancellationToken ct)
    {
        using var response = await http.PostAsync(new Uri(Endpoints.Id, "token"), Form(
            ("scopes", Scopes), ("device_code", code.Code), ("grant_type", "urn:ietf:params:oauth:grant-type:device_code")), ct);
        var body = await ReadAsync(response, ct);
        if (response.IsSuccessStatusCode) return Tokens(body);
        var message = Message(body);
        if (message is "authorization_pending" or "slow_down") return null;
        throw new TwitchAuthException(message == "invalid device code" ? "code expiré" : $"autorisation refusée ({message})");
    }

    /// <exception cref="TwitchAuthException">Il faut relier le compte à nouveau.</exception>
    public async Task<TwitchTokens> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        using var response = await http.PostAsync(new Uri(Endpoints.Id, "token"), Form(
            ("grant_type", "refresh_token"), ("refresh_token", refreshToken)), ct);
        var body = await ReadAsync(response, ct);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            throw new TwitchAuthException("autorisation expirée");
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Twitch indisponible ({(int)response.StatusCode})");
        return Tokens(body);
    }

    public async Task<TwitchUser> ValidateAsync(string accessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Endpoints.Id, "validate"));
        request.Headers.Authorization = new AuthenticationHeaderValue("OAuth", accessToken);
        using var response = await http.SendAsync(request, ct);
        var body = await CheckAsync(response, ct);
        var scopes = body["scopes"] is JsonArray list ? list.Select(n => n?.GetValue<string>() ?? "").ToList() : [];
        return new TwitchUser(Str(body, "user_id"), Str(body, "login"), scopes);
    }

    public async Task RevokeAsync(string accessToken, CancellationToken ct)
    {
        using var response = await http.PostAsync(new Uri(Endpoints.Id, "revoke"), Form(("token", accessToken)), ct);
    }

    /// <summary>Spectateurs du direct en cours, null hors direct.</summary>
    public async Task<int?> GetViewersAsync(string accessToken, string userId, CancellationToken ct)
    {
        var body = await GetAsync(accessToken, $"streams?user_id={Uri.EscapeDataString(userId)}", ct);
        return body["data"]?.AsArray().FirstOrDefault()?["viewer_count"]?.GetValue<int>();
    }

    public async Task<TwitchPerson?> GetLastFollowerAsync(string accessToken, string userId, CancellationToken ct)
    {
        var body = await GetAsync(accessToken, $"channels/followers?broadcaster_id={Uri.EscapeDataString(userId)}&first=1", ct);
        return body["data"]?.AsArray().FirstOrDefault() is { } follower ? Person(follower) : null;
    }

    /// <summary>Abonne la session EventSub à un événement. False si la chaîne n'y a pas droit (pas affiliée).</summary>
    public async Task<bool> SubscribeAsync(string accessToken, string sessionId, string type, string version,
        JsonObject condition, CancellationToken ct)
    {
        using var request = Helix(HttpMethod.Post, accessToken, "eventsub/subscriptions");
        request.Content = JsonContent.Create(new JsonObject
        {
            ["type"] = type, ["version"] = version, ["condition"] = condition,
            ["transport"] = new JsonObject { ["method"] = "websocket", ["session_id"] = sessionId },
        });
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Forbidden) return false;
        await CheckAsync(response, ct);
        return true;
    }

    // --- Actions ---

    public async Task CreateMarkerAsync(string accessToken, string userId, string? description, CancellationToken ct)
    {
        var body = new JsonObject { ["user_id"] = userId };
        if (!string.IsNullOrWhiteSpace(description)) body["description"] = description.Trim();
        var (status, reply) = await SendAsync(HttpMethod.Post, accessToken, "streams/markers", body, ct);
        if (status == HttpStatusCode.NotFound)
            throw new TwitchActionException(Message(reply).Contains("first few seconds", StringComparison.OrdinalIgnoreCase)
                ? "pas de marqueur dans les premières secondes du direct, réessayez" : NotLive);
        Fail(status, reply);
    }

    /// <summary>Renvoie l'adresse du clip ; Twitch le prépare encore quelques secondes.</summary>
    public async Task<string> CreateClipAsync(string accessToken, string userId, CancellationToken ct)
    {
        var (status, reply) = await SendAsync(HttpMethod.Post, accessToken, $"clips?broadcaster_id={Uri.EscapeDataString(userId)}", null, ct);
        if (status == HttpStatusCode.NotFound) throw new TwitchActionException(NotLive);
        if (status == HttpStatusCode.Forbidden) throw new TwitchActionException("les clips sont désactivés ou réservés sur cette chaîne");
        Fail(status, reply);
        var id = reply["data"]?.AsArray().FirstOrDefault()?["id"]?.GetValue<string>() ?? throw new JsonException("clip sans identifiant");
        return "https://clips.twitch.tv/" + id;
    }

    public async Task SendChatAsync(string accessToken, string userId, string message, CancellationToken ct)
    {
        var (status, reply) = await SendAsync(HttpMethod.Post, accessToken, "chat/messages",
            new JsonObject { ["broadcaster_id"] = userId, ["sender_id"] = userId, ["message"] = message }, ct);
        if (status == HttpStatusCode.TooManyRequests) throw new TwitchActionException("trop de messages d'affilée, attendez un peu");
        if (status == (HttpStatusCode)422) throw new TwitchActionException("message trop long");
        Fail(status, reply);
        if (reply["data"]?.AsArray().FirstOrDefault() is { } sent && sent["is_sent"]?.GetValue<bool>() == false)
        {
            var reason = sent["drop_reason"];
            throw new TwitchActionException(reason?["code"]?.GetValue<string>() switch
            {
                "msg_duplicate" => "message identique au précédent, Twitch l'a refusé",
                "slow_mode" => "mode lent du chat, attendez un peu",
                "automod_held" => "message retenu par AutoMod",
                _ => $"message refusé ({reason?["message"]?.GetValue<string>() ?? "sans raison donnée"})",
            });
        }
    }

    /// <summary>Lance une pub ; renvoie sa durée réelle et le délai avant la suivante, en secondes.</summary>
    public async Task<(int Length, int RetryAfter)> StartCommercialAsync(string accessToken, string userId, int seconds, CancellationToken ct)
    {
        var (status, reply) = await SendAsync(HttpMethod.Post, accessToken, "channels/commercial",
            new JsonObject { ["broadcaster_id"] = userId, ["length"] = seconds }, ct);
        if (status == HttpStatusCode.TooManyRequests) throw new TwitchActionException("une pub vient déjà de passer, attendez la fin du délai");
        if (status == HttpStatusCode.BadRequest)
            throw new TwitchActionException(Message(reply).Contains("live", StringComparison.OrdinalIgnoreCase)
                ? NotLive : $"pub refusée ({Message(reply)})");
        Fail(status, reply);
        var data = reply["data"]?.AsArray().FirstOrDefault();
        return (data?["length"]?.GetValue<int>() ?? seconds, data?["retry_after"]?.GetValue<int>() ?? 0);
    }

    public async Task UpdateChannelAsync(string accessToken, string userId, string? title, string? gameId, CancellationToken ct)
    {
        var body = new JsonObject();
        if (!string.IsNullOrWhiteSpace(title)) body["title"] = title.Trim();
        if (gameId is not null) body["game_id"] = gameId;
        var (status, reply) = await SendAsync(HttpMethod.Patch, accessToken, $"channels?broadcaster_id={Uri.EscapeDataString(userId)}", body, ct);
        if (status == HttpStatusCode.BadRequest) throw new TwitchActionException($"modification refusée ({Message(reply)})");
        Fail(status, reply);
    }

    /// <summary>Identifiant d'une catégorie d'après son nom exact, sinon la plus proche ; null si aucune.</summary>
    public async Task<(string Id, string Name)?> FindCategoryAsync(string accessToken, string name, CancellationToken ct)
    {
        var exact = await GetAsync(accessToken, $"games?name={Uri.EscapeDataString(name.Trim())}", ct);
        if (exact["data"]?.AsArray().FirstOrDefault() is { } game) return (game["id"]!.GetValue<string>(), game["name"]!.GetValue<string>());
        var found = await SearchCategoriesAsync(accessToken, name, ct);
        var match = found.FirstOrDefault(c => string.Equals(c.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        return match.Id is null ? null : match;
    }

    public async Task<IReadOnlyList<(string Id, string Name)>> SearchCategoriesAsync(string accessToken, string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var body = await GetAsync(accessToken, $"search/categories?query={Uri.EscapeDataString(query.Trim())}&first=10", ct);
        return body["data"]?.AsArray().Select(c => (c!["id"]!.GetValue<string>(), c["name"]!.GetValue<string>())).ToList() ?? [];
    }

    private const string NotLive = "vous n'êtes pas en direct";

    private async Task<(HttpStatusCode, JsonObject)> SendAsync(HttpMethod method, string accessToken, string path, JsonObject? body,
        CancellationToken ct)
    {
        using var request = Helix(method, accessToken, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, ct);
        var reply = await ReadAsync(response, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new TwitchAuthException("jeton expiré");
        return (response.StatusCode, reply);
    }

    private static void Fail(HttpStatusCode status, JsonObject reply)
    {
        if ((int)status is >= 200 and < 300) return;
        if (status == HttpStatusCode.Forbidden) throw new TwitchActionException("Twitch refuse cette action pour votre chaîne");
        throw new HttpRequestException($"Twitch : {(int)status} {Message(reply)}");
    }

    /// <summary>
    /// Nom affiché, sauf s'il contient des caractères que la police de l'appareil n'a pas
    /// (japonais, coréen…) : on prend alors l'identifiant, toujours en lettres latines.
    /// </summary>
    public static TwitchPerson Person(JsonNode user) => new(Readable(
        user["user_name"]?.GetValue<string>(), user["user_login"]?.GetValue<string>() ?? "?"));

    public static string Readable(string? displayName, string login) =>
        !string.IsNullOrWhiteSpace(displayName) && displayName.All(c => c is >= ' ' and <= '~' or >= '\u00a0' and <= '\u00ff')
            ? displayName : login;

    private async Task<JsonObject> GetAsync(string accessToken, string path, CancellationToken ct)
    {
        using var request = Helix(HttpMethod.Get, accessToken, path);
        using var response = await http.SendAsync(request, ct);
        return await CheckAsync(response, ct);
    }

    private HttpRequestMessage Helix(HttpMethod method, string accessToken, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(Endpoints.Helix, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("Client-Id", clientId);
        return request;
    }

    private static async Task<JsonObject> CheckAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await ReadAsync(response, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new TwitchAuthException("jeton expiré");
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Twitch : {(int)response.StatusCode} {Message(body)}");
        return body;
    }

    private static async Task<JsonObject> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        try
        {
            return JsonNode.Parse(text) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new(fields.Select(f => KeyValuePair.Create(f.Key, f.Value)).Prepend(KeyValuePair.Create("client_id", clientId)));

    private static TwitchTokens Tokens(JsonObject body) => new(Str(body, "access_token"), Str(body, "refresh_token"));

    private static string Str(JsonObject body, string name) =>
        body[name]?.GetValue<string>() ?? throw new JsonException($"réponse de Twitch sans « {name} »");

    private static string Message(JsonObject body) => body["message"]?.GetValue<string>() ?? "réponse inattendue";
}
