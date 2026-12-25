using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EspDeck.Core.Diagnostics;

/// <summary>Choix de l'utilisateur ; <c>Consent</c> vaut null tant que la question n'a pas reçu de réponse.</summary>
public sealed record UsageSettings(bool? Consent = null, string? Id = null, string? LastDay = null);

/// <summary>Tout ce que contient le signal : un numéro tiré au hasard et des numéros de version.</summary>
public sealed record UsageSignal(string Id, string App, string Os, string? Fw);

/// <summary>
/// Signal d'utilisation anonyme, une fois par jour, seulement si l'utilisateur l'a accepté.
/// Il sert à SOSMika pour savoir combien d'installations sont actives et quelles versions sont en service.
/// </summary>
public sealed class UsageReporter(
    Func<UsageSettings> load, Action<UsageSettings> save,
    Func<UsageSignal, CancellationToken, Task<bool>> send, Func<DateTime>? utcNow = null)
{
    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);
    private readonly SemaphoreSlim _busy = new(1, 1);
    private string? _sentWithBoard; // jour où le signal a déjà donné la version du firmware

    public bool? Consent => load().Consent;

    /// <summary>Refuser efface le numéro : en cas de nouvel accord plus tard, il sera tiré à nouveau.</summary>
    public void SetConsent(bool yes)
    {
        var s = load();
        save(yes ? s with { Consent = true, Id = s.Id ?? Guid.NewGuid().ToString() } : new UsageSettings(Consent: false));
    }

    /// <summary>Envoie le signal du jour s'il n'est pas déjà parti ; une deuxième fois si la carte n'était pas branchée.</summary>
    /// <returns>Vrai si un signal vient de partir.</returns>
    public async Task<bool> TickAsync(string app, string? firmware, CancellationToken ct = default)
    {
        await _busy.WaitAsync(ct);
        try
        {
            var s = load();
            if (s.Consent != true || s.Id is null) return false;
            var day = _now().ToString("yyyy-MM-dd");
            var withBoard = !string.IsNullOrEmpty(firmware);
            if (s.LastDay == day && (!withBoard || _sentWithBoard == day)) return false;
            if (!await send(new UsageSignal(s.Id, app, UsageSender.OsLabel(), withBoard ? firmware : null), ct)) return false;
            if (load() is { Consent: true } current) save(current with { LastDay = day });
            if (withBoard) _sentWithBoard = day;
            return true;
        }
        finally
        {
            _busy.Release();
        }
    }
}

public static class UsageSender
{
    public const string DefaultUrl = "https://deck.fevaldes.fr/signal";

    /// <summary>Adresse du relais ; ESPDECK_SIGNAL_URL la remplace pour les essais.</summary>
    public static string Url => Environment.GetEnvironmentVariable("ESPDECK_SIGNAL_URL") is { Length: > 0 } url ? url : DefaultUrl;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>« Windows 10 » ou « Windows 11 », sans numéro de build.</summary>
    public static string OsLabel()
    {
        if (OperatingSystem.IsWindows())
            return Environment.OSVersion.Version is { Major: 10, Build: >= 22000 } ? "Windows 11" : $"Windows {Environment.OSVersion.Version.Major}";
        if (OperatingSystem.IsMacOS()) return "macOS";
        return RuntimeInformation.OSDescription.Split(' ')[0];
    }

    /// <summary>Jamais d'erreur : sans réseau, le signal attendra le lendemain ou la prochaine heure.</summary>
    public static async Task<bool> SendAsync(HttpClient http, UsageSignal signal, string? url = null, CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await http.PostAsJsonAsync(url ?? Url, signal, Json, timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            return false;
        }
    }
}
