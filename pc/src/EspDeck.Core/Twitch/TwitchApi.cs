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

public sealed record TwitchUser(string UserId, string Login);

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
    /// <summary>Lire les followers et les abonnements de sa propre chaîne. Rien d'autre.</summary>
    public const string Scopes = "moderator:read:followers channel:read:subscriptions";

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
        return new TwitchUser(Str(body, "user_id"), Str(body, "login"));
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
