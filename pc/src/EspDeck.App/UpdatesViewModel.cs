using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EspDeck.Core;
using EspDeck.Core.Protocol;
using EspDeck.Core.Updates;

namespace EspDeck.App;

/// <summary>
/// Bandeau des mises à jour : l'application d'abord, puis le firmware de l'appareil.
/// Rien ne s'installe sans un clic.
/// </summary>
public sealed partial class UpdatesViewModel(
    IAppUpdater? app, FirmwareFeed feed, Func<byte[], string, IProgress<double>, Task> sendFirmware, Action<string> log) : ObservableObject
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private enum Offer { None, App, Firmware }

    private Offer _offer;
    private string? _appVersion;
    private FirmwareRelease? _firmware;
    private DeckInfo? _device;
    private readonly HashSet<string> _dismissed = []; // propositions refusées par « Plus tard »
    private bool _checking;
    private bool _keepText; // une erreur reste affichée quand l'appareil se reconnecte

    [ObservableProperty] private bool _isVisible;
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string _actionText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    private bool _isBusy;

    [ObservableProperty] private double _progress;

    public string DismissText => _offer == Offer.None ? "Fermer" : "Plus tard";
    public bool CanAct => !IsBusy && _offer != Offer.None;

    /// <summary>Ferme l'application (après confirmation) en exécutant l'action juste avant.</summary>
    public Func<Action, Task>? QuitAndRun { get; set; }

    /// <summary>Cherche au lancement puis régulièrement, sans rien signaler en cas d'échec (pas d'internet…).</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await CheckAsync(manual: false);
                await Task.Delay(CheckInterval, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // fermeture de l'application
        }
    }

    [RelayCommand]
    private Task CheckNow() => CheckAsync(manual: true);

    internal async Task CheckAsync(bool manual)
    {
        if (_checking || IsBusy) return;
        _checking = true;
        string? error = null;
        try
        {
            if (manual)
            {
                _dismissed.Clear();
                Show(Offer.None, "Recherche des mises à jour…");
            }
            if (app is not null) error = await Try(async () => _appVersion = await app.CheckAsync());
            error = await Try(async () => _firmware = await feed.GetLatestAsync()) ?? error;
        }
        finally
        {
            _checking = false;
        }
        Refresh();
        if (!manual || _offer != Offer.None) return;
        Show(Offer.None, error is not null ? $"Recherche impossible : {error}"
            : _device is null ? "L'application est à jour. Branchez l'appareil pour vérifier son firmware."
            : "Tout est à jour");
    }

    private static async Task<string?> Try(Func<Task> check)
    {
        try
        {
            await check();
            return null;
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return "aucune version publiée";
        }
        catch (Exception e)
        {
            return e.Message;
        }
    }

    internal void OfferApp(string version)
    {
        _appVersion = version;
        Refresh();
    }

    public void ShowDevice(DeckInfo? info)
    {
        if (_device == info) return;
        _device = info;
        if (!IsBusy) Refresh();
    }

    private void Refresh()
    {
        if (_appVersion is not null && !_dismissed.Contains("app " + _appVersion))
            Show(Offer.App, $"ESP32 Deck {_appVersion} est disponible", "Installer et redémarrer");
        else if (FirmwareOffered && !_dismissed.Contains("firmware " + _firmware!.Version))
            Show(Offer.Firmware, $"Firmware {_firmware.Version} disponible pour l'appareil (version actuelle : {_device!.Fw})", "Mettre à jour l'appareil");
        else if (_offer != Offer.None)
            Hide();
    }

    // Un firmware d'un autre protocole demande d'abord une autre version de l'application
    private bool FirmwareOffered => _firmware is { } f && _device is { } d && f.Board == d.Board
        && f.Proto == DeckClient.ProtocolVersion && FirmwareFeed.IsNewer(f.Version, d.Fw);

    [RelayCommand]
    private Task Act() => _offer switch
    {
        _ when IsBusy => Task.CompletedTask,
        Offer.App => UpdateAppAsync(),
        Offer.Firmware => UpdateFirmwareAsync(),
        _ => Task.CompletedTask,
    };

    [RelayCommand]
    private void Dismiss()
    {
        if (_offer == Offer.App) _dismissed.Add("app " + _appVersion);
        if (_offer == Offer.Firmware) _dismissed.Add("firmware " + _firmware!.Version);
        Hide();
        Refresh(); // l'autre mise à jour, s'il y en a une
    }

    private async Task UpdateAppAsync()
    {
        string version = _appVersion!;
        Start($"Téléchargement d'ESP32 Deck {version}…");
        try
        {
            var progress = new Progress<int>(percent => Progress = percent);
            await app!.DownloadAsync(((IProgress<int>)progress).Report);
        }
        catch (Exception e)
        {
            Fail(Offer.App, $"Téléchargement impossible : {e.Message}");
            return;
        }
        IsBusy = false;
        Show(Offer.App, $"ESP32 Deck {version} est prêt à installer", "Installer et redémarrer");
        if (QuitAndRun is not null) await QuitAndRun(app!.ApplyAfterExit);
    }

    private async Task UpdateFirmwareAsync()
    {
        var release = _firmware!;
        Start($"Téléchargement du firmware {release.Version}…");
        try
        {
            var image = await feed.DownloadAsync(release);
            Text = $"Envoi du firmware {release.Version} : ne débranchez pas l'appareil";
            await sendFirmware(image, release.Version, new Progress<double>(value =>
            {
                if (!IsBusy) return; // dernier rapport arrivé après la fin
                Progress = value * 100;
                if (value >= 1) Text = "Redémarrage de l'appareil…";
            }));
        }
        catch (Exception e)
        {
            Fail(Offer.Firmware, $"Firmware non installé : {e.Message}");
            return;
        }
        IsBusy = false;
        log($"Firmware {release.Version} installé");
        Show(Offer.None, $"L'appareil est à jour (firmware {release.Version})");
    }

    private void Start(string text)
    {
        _keepText = false;
        Progress = 0;
        Text = text;
        IsBusy = true;
    }

    private void Fail(Offer offer, string text)
    {
        IsBusy = false;
        log(text);
        _keepText = false;
        Show(offer, text, "Réessayer");
        _keepText = true;
    }

    private void Show(Offer offer, string text, string action = "")
    {
        if (_keepText && offer == _offer) return;
        _keepText = false;
        _offer = offer;
        Text = text;
        ActionText = action;
        IsVisible = true;
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(DismissText));
    }

    private void Hide()
    {
        _keepText = false;
        _offer = Offer.None;
        IsVisible = false;
        OnPropertyChanged(nameof(CanAct));
    }
}
