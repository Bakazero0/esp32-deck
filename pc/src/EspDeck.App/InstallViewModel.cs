using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using EspDeck.Core;
using EspDeck.Core.Flashing;
using EspDeck.Core.Platform;
using EspDeck.Core.Updates;

namespace EspDeck.App;

/// <summary>
/// Installe le firmware du deck sur une carte quelconque, ou lui rend une sauvegarde.
/// Toute la flash est remplacée : rien ne commence sans un clic, et une sauvegarde est proposée avant.
/// </summary>
public sealed partial class InstallViewModel(DeckService deck, FirmwareFeed feed, Func<string, IFlashPort> openPort, Action<string> log) : ObservableObject
{
    private CancellationTokenSource? _cancel;

    [ObservableProperty] private IReadOnlyList<string> _ports = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    private string? _port;

    /// <summary>Faux : remettre un fichier de sauvegarde.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    private bool _installDeck = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(RestoreName))]
    private string? _restoreFile;

    [ObservableProperty] private bool _backupFirst = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    private bool _isRunning;

    /// <summary>Une fois l'écriture commencée, l'interrompre laisserait la carte inutilisable.</summary>
    [ObservableProperty] private bool _canCancel;

    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _isError;

    public bool CanStart => !IsRunning && Port is not null && (InstallDeck || RestoreFile is not null);
    public string RestoreName => RestoreFile is null ? "Aucun fichier choisi" : Path.GetFileName(RestoreFile);

    public void RefreshPorts()
    {
        var boards = PlatformServices.BoardPorts();
        Ports = boards.Count > 0 ? boards : PlatformServices.CandidatePorts();
        Port = Ports.Contains(Port) ? Port : Ports.FirstOrDefault();
        if (Ports.Count == 0) Show("Aucune carte détectée. Branchez-la avec un câble qui transmet les données.");
        else if (!IsError) Show("");
    }

    public void Cancel() => _cancel?.Cancel();

    /// <param name="backupPath">Fichier où copier d'abord le contenu de la carte, ou null.</param>
    public async Task RunAsync(string? backupPath)
    {
        if (!CanStart) return;
        string port = Port!;
        _cancel = new CancellationTokenSource();
        (IsRunning, CanCancel, Progress) = (true, true, 0);
        bool resume = false, writing = false;
        try
        {
            // L'image est prête et contrôlée avant de toucher à la carte
            Show(InstallDeck ? "Téléchargement du firmware…" : "Lecture du fichier…");
            var image = InstallDeck ? await DownloadAsync(_cancel.Token) : await File.ReadAllBytesAsync(RestoreFile!, _cancel.Token);
            EspFlasher.CheckImage(image);

            resume = await deck.StopAsync();
            await Task.Run(() => Flash(port, image, backupPath, () => writing = true, _cancel.Token));
            Show(InstallDeck
                ? "Firmware installé. La carte va être reconnue comme un deck et recevoir votre profil."
                : "Sauvegarde remise en place. La carte a redémarré.");
            log(InstallDeck ? $"Firmware installé sur la carte ({port})" : $"Sauvegarde remise sur la carte ({port})");
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested)
        {
            Show("Annulé. La carte n'a pas été modifiée.");
        }
        catch (Exception e)
        {
            string state = writing ? "L'installation est incomplète : réessayez sans débrancher la carte." : "La carte n'a pas été modifiée.";
            Show($"Échec : {Explain(e)}. {state}", error: true);
            log($"Installation sur la carte : échec ({e.Message})");
        }
        finally
        {
            if (resume) deck.Start();
            _cancel.Dispose();
            _cancel = null;
            (IsRunning, CanCancel) = (false, false);
        }
    }

    private async Task<byte[]> DownloadAsync(CancellationToken ct)
    {
        var release = await feed.GetLatestAsync(ct);
        if (release.Full is null) throw new InvalidDataException("la dernière version publiée ne contient pas l'image complète");
        return await feed.DownloadAsync(release.Full, ct);
    }

    private void Flash(string port, byte[] image, string? backupPath, Action writingStarted, CancellationToken ct)
    {
        using var flasher = new EspFlasher(openPort(port));
        bool failed = true;
        try
        {
            Post(() => Show("Connexion à la carte…"));
            flasher.Connect(ct);
            if (backupPath is not null) Backup(flasher, backupPath, ct);
            ct.ThrowIfCancellationRequested();

            writingStarted();
            Post(() =>
            {
                (CanCancel, Progress) = (false, 0);
                Show("Écriture : ne débranchez pas la carte");
            });
            flasher.Write(image, new Reporter(this));
            failed = false;
        }
        finally
        {
            try
            {
                flasher.Reset();
            }
            catch (Exception) when (failed)
            {
                // carte débranchée : l'erreur d'origine est plus utile
            }
        }
    }

    // Le fichier n'apparaît sous son nom qu'une fois complet
    private void Backup(EspFlasher flasher, string path, CancellationToken ct)
    {
        Post(() => Show("Sauvegarde de la carte (environ 4 minutes)…"));
        var temporary = path + ".partiel";
        try
        {
            using (var file = File.Create(temporary)) flasher.Backup(file, new Reporter(this), ct);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static string Explain(Exception e) => e switch
    {
        UnauthorizedAccessException => "le port est utilisé par un autre programme, ou le dossier est protégé",
        _ => e.Message.TrimEnd('.'),
    };

    private void Show(string message, bool error = false) => (Message, IsError) = (message, error);

    private static void Post(Action action) => Dispatcher.UIThread.Post(action);

    /// <summary>Transmet l'avancement sans inonder l'interface.</summary>
    private sealed class Reporter(InstallViewModel owner) : IProgress<double>
    {
        private double _last = -1;

        public void Report(double value)
        {
            if (value < _last + 0.002 && value < 1 && value >= _last) return;
            _last = value;
            Post(() =>
            {
                if (owner.IsRunning) owner.Progress = value * 100;
            });
        }
    }
}
