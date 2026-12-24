using System.Diagnostics;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using EspDeck.Core.Diagnostics;

namespace EspDeck.App;

/// <summary>Signaler un bug ou proposer une idée : le message part directement à SOSMika, après relecture.</summary>
public sealed partial class FeedbackViewModel(
    Func<Feedback, CancellationToken, Task<FeedbackResult>> send, Func<IReadOnlyList<string>> appLog, string appVersion) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBug), nameof(IsIdea), nameof(Placeholder), nameof(CanSend), nameof(Preview))]
    private FeedbackKind _kind = FeedbackKind.Bug;

    public bool IsBug
    {
        get => Kind == FeedbackKind.Bug;
        set { if (value) Kind = FeedbackKind.Bug; }
    }

    public bool IsIdea
    {
        get => Kind == FeedbackKind.Idea;
        set { if (value) Kind = FeedbackKind.Idea; }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend), nameof(Preview))]
    private string _message = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    private string _contact = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    private bool _includeLog = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private bool _sending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private bool _sent;

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _failed;

    public string Placeholder => IsBug
        ? "Ce qui s'est passé, et ce que vous faisiez juste avant. Ex. : « la touche OBS ne fait plus rien depuis la mise à jour »."
        : "Votre idée : une nouvelle action, une amélioration, ce qui vous manque…";

    public bool CanSend => Message.Trim().Length >= 3 && !Sending && !Sent;

    private static string OsName => $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})";

    public Feedback Build()
    {
        string? log = null;
        if (IsBug && IncludeLog)
        {
            var lines = appLog();
            log = "Journal de l'application (le plus récent en bas)" + Environment.NewLine +
                  (lines.Count == 0 ? "(vide)" : string.Join(Environment.NewLine, lines));
        }
        return new Feedback(Kind, Message, Contact, appVersion, OsName, Report: log);
    }

    /// <summary>Exactement ce qui sera envoyé.</summary>
    public string Preview => FeedbackSender.Preview(Build());

    public async Task SendAsync()
    {
        if (!CanSend) return;
        Sending = true;
        Failed = false;
        Status = "Envoi…";
        try
        {
            var result = await send(Build(), CancellationToken.None);
            Sent = result.Sent;
            Failed = !result.Sent;
            Status = result.Sent ? result.Message : result.Message + " Vous pouvez aussi l'envoyer par mail.";
        }
        finally
        {
            Sending = false;
        }
    }

    /// <summary>Solution de secours : un mail prêt à envoyer, avec le même texte.</summary>
    public void SendByMail()
    {
        var subject = IsBug ? $"Bug ESP32 Deck {appVersion}" : $"Idée pour ESP32 Deck {appVersion}";
        var body = FeedbackSender.Preview(Build());
        if (body.Length > 1800) body = body[..1800] + "…"; // les liens mailto trop longs ne s'ouvrent pas
        var mailto = $"mailto:{DiagnosticViewModel.SupportAddress}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body)}";
        try
        {
            Process.Start(new ProcessStartInfo(mailto) { UseShellExecute = true });
            Status = "Un mail s'est ouvert : vérifiez-le puis envoyez-le.";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Status = $"Aucune messagerie trouvée : écrivez à {DiagnosticViewModel.SupportAddress}.";
        }
    }
}
