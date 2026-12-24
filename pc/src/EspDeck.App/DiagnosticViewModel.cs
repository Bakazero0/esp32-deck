using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using EspDeck.Core;
using EspDeck.Core.Diagnostics;
using EspDeck.Core.Flashing;
using EspDeck.Core.Platform;
using EspDeck.Core.Protocol;

namespace EspDeck.App;

public enum DiagnosticStep { Intro, Running, Colors, Touch, Report }

/// <summary>
/// Diagnostic d'une carte qui marche mal : ce que le firmware sait d'elle, deux tests guidés (couleurs, tactile)
/// et, si le firmware ne répond pas, ce que dit la puce elle-même. Le rapport s'enregistre dans un fichier à envoyer.
/// </summary>
public sealed partial class DiagnosticViewModel(DeckService deck, Func<string, IFlashPort> openPort,
    Func<IReadOnlyList<string>> appLog, string appVersion, Func<IReadOnlyList<string>>? boardPorts = null,
    Func<CancellationToken, Task<IReadOnlyList<KnownBoard>>>? loadBoards = null,
    Func<Feedback, CancellationToken, Task<FeedbackResult>>? sendFeedback = null) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIntro), nameof(IsRunning), nameof(IsColors), nameof(IsTouch), nameof(IsReport))]
    private DiagnosticStep _step = DiagnosticStep.Intro;

    public bool IsIntro => Step == DiagnosticStep.Intro;
    public bool IsRunning => Step == DiagnosticStep.Running;
    public bool IsColors => Step == DiagnosticStep.Colors;
    public bool IsTouch => Step == DiagnosticStep.Touch;
    public bool IsReport => Step == DiagnosticStep.Report;

    [ObservableProperty] private string _description = "";
    [ObservableProperty] private bool _includeBootLog;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _touchText = "";
    [ObservableProperty] private string _reportText = "";
    [ObservableProperty] private string _savedText = "";
    [ObservableProperty] private string _contact = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private bool _sending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private bool _sent;

    public bool CanSend => sendFeedback is not null && !Sending && !Sent;

    /// <summary>Verdict de compatibilité, pour le résumé de l'envoi.</summary>
    private string? _verdict;

    private TaskCompletionSource<string>? _colors;
    private TaskCompletionSource? _touchDone;
    private readonly List<(int X, int Y)> _touches = [];

    /// <summary>Réponse à « quelles couleurs voyez-vous ? ».</summary>
    public void AnswerColors(string answer) => _colors?.TrySetResult(answer);

    /// <summary>Fenêtre fermée en plein test : on termine sans attendre, la mire est retirée.</summary>
    public void Abort()
    {
        _colors?.TrySetResult("(test interrompu)");
        _touchDone?.TrySetResult();
    }

    /// <summary>On ne peut pas (ou plus) toucher les cibles.</summary>
    public void SkipTouch() => _touchDone?.TrySetResult();

    private void OnTouched(int x, int y) => Dispatcher.UIThread.Post(() =>
    {
        if (_touchDone is null || _touches.Count >= TouchCheck.Targets.Length) return;
        _touches.Add((x, y));
        ShowTouchProgress();
        if (_touches.Count == TouchCheck.Targets.Length) _touchDone.TrySetResult();
    });

    private void ShowTouchProgress() => TouchText = _touches.Count < TouchCheck.Targets.Length
        ? $"Touchez la cible {_touches.Count + 1}. ({_touches.Count} sur {TouchCheck.Targets.Length})"
        : "Merci !";

    public async Task RunAsync()
    {
        Step = DiagnosticStep.Running;
        var report = new DiagnosticReport();
        report.Add("Général",
            $"Date : {DateTime.Now:yyyy-MM-dd HH:mm}",
            $"Logiciel : ESP32 Deck {appVersion}",
            $"Système : {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        report.Add("Problème décrit", string.IsNullOrWhiteSpace(Description) ? "(non décrit)" : Description.Trim());

        Status = "Recherche de la carte…";
        var status = deck.Status;
        var ports = PlatformServices.CandidatePorts();
        var boards = (boardPorts ?? PlatformServices.BoardPorts)();
        report.Add("USB",
            $"Ports série : {(ports.Count == 0 ? "aucun" : string.Join(", ", ports))}",
            $"Cartes à puce USB CH340 : {(boards.Count == 0 ? "aucune" : string.Join(", ", boards))}",
            $"Problème USB repéré : {PlatformServices.UsbProblem()}",
            $"État de la liaison : {status.State}{(status.Port is null ? "" : $" sur {status.Port}")}");

        bool connected = status.State is DeckState.Connected or DeckState.Syncing && status.Info is not null;
        if (connected)
        {
            var info = status.Info!;
            report.Add("Firmware",
                $"Version {info.Fw}, protocole {info.Proto}, carte « {info.Board} », écran {string.Join("×", info.Screen)}",
                $"Fonctions : {(info.Features is { Length: > 0 } f ? string.Join(", ", f) : "aucune")}",
                $"Partition {info.Partition}, {info.FsFree / 1024} Ko libres, configuration {(info.ConfigSha256 is null ? "absente" : "présente")}");
            if (info.HasDiag) await RunDeviceTestsAsync(report);
            else report.Add("Diagnostic de l'appareil", $"Le firmware {info.Fw} ne sait pas répondre au diagnostic : il faut la version 0.6.0 ou plus récente.");
        }

        Step = DiagnosticStep.Running;
        if (!connected || IncludeBootLog) await ReadChipAsync(report, boards);

        var log = appLog();
        report.Add("Journal de l'application (le plus récent en bas)", log.Count == 0 ? ["(vide)"] : log);

        ReportText = report.ToText();
        Step = DiagnosticStep.Report;
    }

    private async Task RunDeviceTestsAsync(DiagnosticReport report)
    {
        string? json = null;
        string colors = "(test interrompu)";
        try
        {
            Status = "Lecture de l'appareil…";
            await deck.OnDeviceAsync((c, ct) => c.DiagAsync(screen: true, ct));

            _colors = new TaskCompletionSource<string>();
            Step = DiagnosticStep.Colors;
            colors = await _colors.Task;

            _touches.Clear();
            ShowTouchProgress();
            _touchDone = new TaskCompletionSource();
            deck.DiagTouched += OnTouched;
            Step = DiagnosticStep.Touch;
            try
            {
                await _touchDone.Task;
            }
            finally
            {
                deck.DiagTouched -= OnTouched;
                _touchDone = null;
            }

            Step = DiagnosticStep.Running;
            Status = "Lecture de l'appareil…";
            json = await deck.OnDeviceAsync((c, ct) => c.DiagAsync(screen: false, ct));
            report.Add("Tests guidés",
                $"Couleurs vues (attendu : rouge, vert, bleu de haut en bas) : {colors}",
                $"Tactile : {TouchCheck.Analyze(_touches)}",
                $"Positions touchées : {(_touches.Count == 0 ? "aucune" : string.Join(" ; ", _touches.Select((t, i) => $"{i + 1} = ({t.X}, {t.Y})")))}",
                $"Positions attendues : {string.Join(" ; ", TouchCheck.Targets.Select((t, i) => $"{i + 1} = ({t.X}, {t.Y})"))}");
        }
        catch (Exception e) when (e is DeckException or TimeoutException or IOException)
        {
            report.Add("Diagnostic de l'appareil", $"Interrompu : {e.Message}");
            return;
        }

        bool? testsPassed = colors.EndsWith("(correct)") && TouchCheck.Analyze(_touches).StartsWith("tactile correct") ? true
            : colors == "(test interrompu)" || _touches.Count < TouchCheck.Targets.Length ? null : false;
        await AddCompatibilityAsync(report, json, testsPassed);

        try
        {
            var diag = DeviceDiag.Parse(json);
            _problems.AddRange(diag.Problems);
            report.Add("Points à vérifier", diag.Problems.Count == 0 ? ["aucun repéré automatiquement"] : diag.Problems.Select(p => "- " + p));
            report.Add("Appareil", diag.Lines);
            report.Add("Derniers messages du firmware", diag.Logs.Count == 0 ? ["(aucun)"] : diag.Logs);
        }
        catch (System.Text.Json.JsonException e)
        {
            report.Add("Appareil", $"Réponse illisible : {e.Message}");
        }
        report.Add("Données brutes de l'appareil", json);
    }

    /// <summary>La carte est-elle dans la liste des cartes compatibles ? Sinon, la fiche à y ajouter.</summary>
    private async Task AddCompatibilityAsync(DiagnosticReport report, string json, bool? testsPassed)
    {
        var signature = BoardSignature.FromDiag(json);
        if (signature is null) return;
        Status = "Comparaison avec la liste des cartes compatibles…";
        var boards = await (loadBoards ?? (_ => Task.FromResult(BoardCatalog.Embedded())))(CancellationToken.None);
        var verdict = BoardCatalog.Judge(boards, signature, testsPassed);
        if (verdict.NeedsDeclaration) _problems.Add(verdict.Summary);
        _verdict = verdict.Summary;
        report.Add("Compatibilité", verdict.Summary, $"Signature : {signature.ToJson()}");
    }

    /// <summary>Ce que dit la puce elle-même : journal de démarrage, modèle et mémoire. Redémarre la carte.</summary>
    private async Task ReadChipAsync(DiagnosticReport report, IReadOnlyList<string> boards)
    {
        if (boards.Count == 0)
        {
            report.Add("Puce", "Aucune carte à puce CH340 branchée : rien à lire.");
            return;
        }
        Status = "Lecture de la puce (la carte redémarre)…";
        bool resume = await deck.StopAsync();
        try
        {
            foreach (var port in boards)
            {
                var lines = new List<string> { $"Port {port}" };
                await Task.Run(() =>
                {
                    try
                    {
                        using var serial = openPort(port);
                        var boot = BootLog.Capture(serial);
                        lines.Add("Journal de démarrage :");
                        lines.Add(boot.Length == 0 ? "(rien reçu)" : boot);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException)
                    {
                        lines.Add($"Journal de démarrage illisible : {e.Message}");
                    }
                    try
                    {
                        using var flasher = new EspFlasher(openPort(port));
                        var chip = flasher.Identify();
                        lines.Add($"Programme d'amorçage : {chip.Chip}, flash {chip.FlashBytes / 1024 / 1024} Mo (identifiant 0x{chip.FlashId:X6})" +
                                  (chip.SecureBoot || chip.Encrypted ? ", carte protégée par son fabricant" : ""));
                    }
                    catch (Exception e) when (e is FlashException or IOException or UnauthorizedAccessException or TimeoutException
                                                  or InvalidOperationException)
                    {
                        lines.Add($"Programme d'amorçage injoignable : {e.Message}");
                    }
                });
                report.Add($"Puce ({port})", lines);
            }
        }
        finally
        {
            if (resume) deck.Start();
        }
    }

    /// <summary>Adresse où envoyer les rapports.</summary>
    public const string SupportAddress = "sosmika@fevaldes.fr";

    private readonly List<string> _problems = [];

    /// <summary>Enregistre le rapport sur le Bureau et montre le fichier.</summary>
    public string Save()
    {
        var path = WriteFile();
        SavedText = $"Enregistré : {path}";
        Reveal(path);
        return path;
    }

    /// <summary>Envoie le rapport directement à SOSMika (relais HTTPS). En cas d'échec, le mail reste possible.</summary>
    public async Task SendAsync()
    {
        if (!CanSend) return;
        Sending = true;
        SavedText = "Envoi…";
        try
        {
            var title = _verdict ?? (_problems.Count > 0 ? _problems[0] : "Aucun problème repéré automatiquement");
            var feedback = new Feedback(FeedbackKind.Diagnostic, Description, Contact, appVersion,
                $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})", title, ReportText);
            var result = await sendFeedback!(feedback, CancellationToken.None);
            Sent = result.Sent;
            SavedText = result.Sent ? "Rapport envoyé à SOSMika. Merci !" : result.Message + " Utilisez « Par mail » à la place.";
        }
        finally
        {
            Sending = false;
        }
    }

    /// <summary>
    /// Ouvre un mail prêt à envoyer dans la messagerie installée, rapport joint. Sans messagerie installée
    /// (messagerie dans le navigateur), le mail s'ouvre avec un résumé et le fichier est montré pour le joindre.
    /// </summary>
    public void SendByMail()
    {
        var path = WriteFile();
        var subject = $"Diagnostic ESP32 Deck {appVersion}";
        if (OperatingSystem.IsWindows() && WindowsMail.Compose(SupportAddress, subject, MailBody(attached: true), path))
        {
            SavedText = $"Votre messagerie a préparé le mail, rapport joint : vérifiez-le puis envoyez-le. (Fichier : {path})";
            return;
        }
        var mailto = $"mailto:{SupportAddress}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(MailBody(attached: false))}";
        try
        {
            Process.Start(new ProcessStartInfo(mailto) { UseShellExecute = true });
            SavedText = $"Un mail s'est ouvert : joignez-y le fichier montré dans l'explorateur, puis envoyez-le. (Fichier : {path})";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SavedText = $"Aucune messagerie trouvée : envoyez le fichier à {SupportAddress}. (Fichier : {path})";
        }
        Reveal(path);
    }

    /// <summary>Texte du mail : le problème et les anomalies repérées ; le détail est dans le fichier.</summary>
    private string MailBody(bool attached)
    {
        var lines = new List<string>
        {
            "Bonjour,", "",
            "Voici le diagnostic de ma carte ESP32 Deck.", "",
            "Problème : " + (string.IsNullOrWhiteSpace(Description) ? "(non décrit)" : Description.Trim()), "",
            "Points à vérifier :",
        };
        lines.AddRange(_problems.Count == 0 ? ["- aucun repéré automatiquement"] : _problems.Select(p => "- " + p));
        lines.Add("");
        lines.Add(attached ? "Le rapport complet est en pièce jointe." : "Le rapport complet est dans le fichier joint (à ajouter à ce mail).");
        return DiagnosticReport.Anonymize(string.Join("\r\n", lines));
    }

    private string WriteFile()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var path = Path.Combine(folder, $"diagnostic-esp32-deck-{DateTime.Now:yyyy-MM-dd-HHmm}.txt");
        File.WriteAllText(path, ReportText);
        return path;
    }

    private static void Reveal(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // le fichier est enregistré, c'est l'essentiel
        }
    }
}
