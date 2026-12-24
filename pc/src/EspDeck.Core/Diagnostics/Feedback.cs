using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EspDeck.Core.Diagnostics;

public enum FeedbackKind { Bug, Idea, Diagnostic }

/// <summary>Retour envoyé à SOSMika : un bug, une idée ou un rapport de diagnostic.</summary>
/// <param name="Title">Résumé d'une ligne (pour un diagnostic : le verdict).</param>
/// <param name="Report">Rapport de diagnostic ou journal de l'application, déjà anonymisé.</param>
public sealed record Feedback(
    FeedbackKind Kind, string Message, string? Contact, string AppVersion, string System,
    string? Title = null, string? Report = null)
{
    public const int MaxMessage = 5000;
    public const int MaxContact = 200;
}

public sealed record FeedbackResult(bool Sent, string Message);

/// <summary>
/// Dépose les retours sur le relais de SOSMika (HTTPS). Rien ne part sans un clic de l'utilisateur ;
/// ce qui est envoyé est exactement ce que montre <see cref="Preview"/>.
/// </summary>
public static class FeedbackSender
{
    public const string DefaultUrl = "https://deck.fevaldes.fr/retours";

    /// <summary>Adresse du relais ; ESPDECK_FEEDBACK_URL la remplace pour les essais.</summary>
    public static string Url => Environment.GetEnvironmentVariable("ESPDECK_FEEDBACK_URL") is { Length: > 0 } url ? url : DefaultUrl;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record Payload(string Type, string Message, string? Contact, string App, string System, string? Title, string? Report);

    private static Payload ToPayload(Feedback f) => new(
        f.Kind switch { FeedbackKind.Bug => "bug", FeedbackKind.Idea => "idee", _ => "diagnostic" },
        DiagnosticReport.Anonymize(Clip(f.Message.Trim(), Feedback.MaxMessage)),
        string.IsNullOrWhiteSpace(f.Contact) ? null : Clip(f.Contact.Trim(), Feedback.MaxContact),
        f.AppVersion, f.System,
        f.Title is null ? null : Clip(f.Title, 300),
        f.Report is null ? null : DiagnosticReport.Anonymize(f.Report));

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>Ce qui part, tel quel, pour le montrer avant l'envoi.</summary>
    public static string Preview(Feedback feedback)
    {
        var p = ToPayload(feedback);
        var lines = new List<string>
        {
            $"Type : {feedback.Kind switch { FeedbackKind.Bug => "bug", FeedbackKind.Idea => "idée", _ => "diagnostic" }}",
            $"Logiciel : ESP32 Deck {p.App} · {p.System}",
            $"Contact : {p.Contact ?? "(aucun)"}",
        };
        if (p.Title is not null) lines.Add($"Résumé : {p.Title}");
        lines.Add("");
        lines.Add(p.Message.Length == 0 ? "(pas de message)" : p.Message);
        if (p.Report is not null)
        {
            lines.Add("");
            lines.Add("— Joint —");
            lines.Add(p.Report);
        }
        return string.Join(Environment.NewLine, lines);
    }

    public static async Task<FeedbackResult> SendAsync(HttpClient http, Feedback feedback, string? url = null, CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await http.PostAsJsonAsync(url ?? Url, ToPayload(feedback), Json, timeout.Token);
            if (response.IsSuccessStatusCode) return new FeedbackResult(true, "Envoyé à SOSMika. Merci !");
            return new FeedbackResult(false, (int)response.StatusCode switch
            {
                429 => "Trop d'envois depuis cette connexion : réessayez dans une heure.",
                413 => "Le message est trop gros pour être envoyé.",
                503 => "La boîte de SOSMika est pleine pour l'instant : réessayez plus tard.",
                400 => "Le message a été refusé : vérifiez qu'il n'est pas vide.",
                _ => $"Le serveur a répondu {(int)response.StatusCode}.",
            });
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            return new FeedbackResult(false, "Serveur injoignable : vérifiez la connexion à Internet.");
        }
    }
}
