using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EspDeck.Core;
using EspDeck.Core.Actions;
using EspDeck.Core.Flashing;
using EspDeck.Core.Icons;
using EspDeck.Core.Obs;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;
using EspDeck.Core.Protocol;
using EspDeck.Core.Sync;
using EspDeck.Core.Twitch;
using EspDeck.Core.Updates;

namespace EspDeck.App;

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private const int MaxLogLines = 200;
    private const int HotkeyTestDelay = 3; // secondes pour passer sur la fenêtre visée

    private static readonly IBrush ConnectedBrush = new SolidColorBrush(Color.Parse("#22c55e"));
    private static readonly IBrush BusyBrush = new SolidColorBrush(Color.Parse("#3b82f6"));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#f87171"));
    private static readonly IBrush OfflineBrush = new SolidColorBrush(Color.Parse("#6b7280"));

    private readonly ProfileStore _store;
    private readonly SettingsStore _settings;
    private readonly ObsService _obs = new();
    private readonly ActionRunner _actions;
    private readonly DeckService _deck;
    private readonly TwitchService _twitch;
    private readonly DispatcherTimer _statsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CancellationTokenSource _cts = new();
    private volatile Profile _profile = new(); // profil appliqué ; l'éditeur travaille sur une copie

    [ObservableProperty] private string _statusText = "Recherche de l'appareil…";
    [ObservableProperty] private string _deviceText = "Non connecté";
    [ObservableProperty] private IBrush _statusBrush = OfflineBrush;
    [ObservableProperty] private string _lastLog = "";
    [ObservableProperty] private bool _isLogOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommitText))]
    private bool _isConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProfileBroken))]
    private EditorViewModel? _editor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProfileBroken))]
    private string? _profileError;

    public ObservableCollection<string> LogLines { get; } = [];
    public string ProfileFolder => _store.Folder;
    public static string Credit { get; } = $"v{typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)} · fait par SOSMika";
    public bool IsProfileBroken => Editor is null && ProfileError is not null;

    /// <summary>Sans appareil, le profil est seulement enregistré ; il partira à la prochaine connexion.</summary>
    public string CommitText => IsConnected ? "Envoyer vers l'appareil" : "Enregistrer";

    public UpdatesViewModel Updates { get; }

    /// <summary>Installation du firmware sur une carte, choisie par l'utilisateur.</summary>
    public InstallViewModel Installer { get; }

    /// <summary>Une carte est branchée mais n'a pas le firmware du deck.</summary>
    [ObservableProperty] private bool _isUnknownBoard;
    [ObservableProperty] private bool _isMissingDriver;
    [ObservableProperty] private bool _isBadConnection;

    public MainViewModel(ProfileStore? store = null, IAppUpdater? updater = null)
    {
        _store = store ?? new ProfileStore();
        _settings = new SettingsStore(_store.Folder);
        ObsSettings = _settings.LoadObs();
        _actions = new ActionRunner(PlatformServices.CreateInputSimulator(), PlatformServices.CreateWindowActivator(), _obs);
        _deck = new DeckService(() => _profile, _actions, () => _obs.State, CurrentStats);
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("EspDeck");
        var twitchHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        twitchHttp.DefaultRequestHeaders.UserAgent.ParseAdd("EspDeck");
        _twitch = new TwitchService(twitchHttp, TwitchService.DefaultClientId, _settings.LoadTwitch, _settings.SaveTwitch);
        _twitch.StateChanged += state => Dispatcher.UIThread.Post(() => ShowTwitch(state));
        _twitch.Log += message => Dispatcher.UIThread.Post(() => AddLog(message));
        _statsTimer.Tick += (_, _) => Editor?.ShowStats(CurrentStats());
        var feed = new FirmwareFeed(http, UpdateAddresses.Files);
        Installer = new InstallViewModel(_deck, feed, port => new SerialFlashPort(port), AddLog);
        Updates = new UpdatesViewModel(updater, feed, _deck.UpdateFirmwareAsync, AddLog);
        _deck.StatusChanged += status => Dispatcher.UIThread.Post(() => ShowStatus(status));
        _deck.Log += message => Dispatcher.UIThread.Post(() => AddLog(message));
        _obs.StateChanged += state => Dispatcher.UIThread.Post(() => ShowObs(state));
        _obs.Log += message => Dispatcher.UIThread.Post(() => AddLog(message));
        LoadProfile();
    }

    /// <summary>Sans profil lisible on ne démarre pas la synchronisation : elle effacerait celui de l'appareil.</summary>
    public void Start()
    {
        _obs.Configure(ObsSettings);
        _twitch.Start();
        _statsTimer.Start();
        if (Editor is not null) _deck.Start();
        _ = Updates.RunAsync(_cts.Token);
    }

    // --- Lancement avec Windows ---

    private readonly IAutoStart? _autoStart = PlatformServices.CreateAutoStart();

    public bool CanAutoStart => _autoStart is not null;

    public bool AutoStart
    {
        get => _autoStart?.IsEnabled == true;
        set
        {
            try
            {
                _autoStart?.Set(value);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                AddLog($"Réglage du démarrage impossible : {e.Message}");
            }
            OnPropertyChanged();
        }
    }

    // --- OBS ---

    public ObsSettings ObsSettings { get; private set; }

    [ObservableProperty] private string _obsText = "Non configuré";
    [ObservableProperty] private IBrush _obsBrush = OfflineBrush;

    public void ApplyObsSettings(ObsSettings settings)
    {
        ObsSettings = settings;
        try
        {
            _settings.SaveObs(settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AddLog($"Réglages OBS non enregistrés : {e.Message}");
        }
        _obs.Configure(settings);
    }

    private void ShowObs(ObsState state)
    {
        (ObsText, ObsBrush) = state.Status switch
        {
            ObsStatus.Connected => ($"Connecté · {state.CurrentScene}", ConnectedBrush),
            ObsStatus.Searching => ("En attente d'OBS", OfflineBrush),
            ObsStatus.WrongPassword => ("Mot de passe refusé", ErrorBrush),
            _ => ("Non configuré", OfflineBrush),
        };
        Editor?.ShowObs(state);
    }

    // --- Twitch ---

    [ObservableProperty] private string _twitchText = "Non relié";
    [ObservableProperty] private IBrush _twitchBrush = OfflineBrush;
    [ObservableProperty] private TwitchState _twitchState = new();

    public bool IsTwitchAvailable => TwitchState.Status != TwitchStatus.Unavailable;

    /// <summary>Le code à saisir s'affiche dans la fenêtre Twitch, qui ouvre le navigateur.</summary>
    public void LinkTwitch() => _twitch.Link();

    public void CancelTwitchLink() => _twitch.CancelLink();

    public void UnlinkTwitch()
    {
        _twitch.Unlink();
        AddLog("Twitch : compte délié");
    }

    private void ShowTwitch(TwitchState state)
    {
        TwitchState = state;
        OnPropertyChanged(nameof(IsTwitchAvailable));
        (TwitchText, TwitchBrush) = state.Status switch
        {
            TwitchStatus.Linked => ($"Relié · {state.Login}", ConnectedBrush),
            TwitchStatus.Linking => ("Code à saisir sur twitch.tv", BusyBrush),
            TwitchStatus.Connecting => ("Connexion…", BusyBrush),
            TwitchStatus.Offline => ("Twitch injoignable", ErrorBrush),
            TwitchStatus.Unavailable => ("Pas encore disponible", OfflineBrush),
            _ => (state.Error is null ? "Non relié" : "Liaison à refaire", state.Error is null ? OfflineBrush : ErrorBrush),
        };
    }

    private IReadOnlyDictionary<string, StatItem> CurrentStats() => StatsBoard.Compute(_obs.State, _twitch.State, DateTime.UtcNow);

    /// <summary>Relit le profil du disque ; les modifications en cours sont perdues.</summary>
    [RelayCommand]
    private void ReloadProfile()
    {
        if (!LoadProfile()) return;
        _deck.RequestSync();
        _deck.Start();
    }

    [RelayCommand]
    private void StartFresh()
    {
        try
        {
            AddLog($"Ancien profil conservé : {_store.SetAside()}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ProfileError = e.Message;
            return;
        }
        ReloadProfile();
    }

    [RelayCommand]
    private void OpenDriverPage() => UsbHelp.OpenDriverPage();

    [RelayCommand]
    private void OpenProfileFolder() =>
        Process.Start(new ProcessStartInfo { FileName = _store.Folder, UseShellExecute = true })?.Dispose();

    /// <summary>Enregistre le profil édité, l'applique et l'envoie à l'appareil.</summary>
    [RelayCommand]
    private void Commit() => TryCommit();

    public bool TryCommit()
    {
        if (Editor is null) return false;
        try
        {
            var profile = Editor.Snapshot();
            _store.Save(profile);
            _profile = profile;
            Editor.MarkSaved();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AddLog($"Enregistrement impossible : {e.Message}");
            IsLogOpen = true;
            return false;
        }
        AddLog("Profil enregistré");
        _deck.RequestSync();
        return true;
    }

    [RelayCommand]
    private void Revert() => Editor?.Revert();

    /// <summary>Exécute l'action de la touche sélectionnée, telle qu'elle est dans l'éditeur.</summary>
    [RelayCommand]
    private async Task TestButton()
    {
        if (Editor?.SelectedTile?.Def is not { Action: { } action } button) return;
        if (action is HotkeyAction)
        {
            AddLog($"Test : raccourci envoyé dans {HotkeyTestDelay} s, passez sur la fenêtre visée");
            await Task.Delay(TimeSpan.FromSeconds(HotkeyTestDelay));
        }
        try
        {
            await Task.Run(() => _actions.RunAsync(action));
            AddLog($"Test de « {button.Label} » : fait");
        }
        catch (Exception e)
        {
            AddLog($"Test de « {button.Label} » : échec ({e.Message})");
        }
    }

    /// <summary>Importe une image et l'affecte à la touche.</summary>
    public void ImportIcon(TileViewModel tile, string path)
    {
        try
        {
            tile.SetIcon(_store.ImportIcon(path));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AddLog($"Image non importée : {e.Message}");
        }
    }

    public IAppCatalog? Apps { get; } = PlatformServices.CreateAppCatalog();

    /// <summary>Affecte une application installée à la touche, avec son icône.</summary>
    public async Task UseAppAsync(TileViewModel tile, InstalledApp app)
    {
        string? iconPath = null;
        try
        {
            await Apps!.LoadIconsAsync([app], 256, (_, bitmap) =>
            {
                if (bitmap is null) return;
                using (bitmap)
                using (var cropped = IconRenderer.CropPlate(bitmap))
                    iconPath = _store.SaveIcon(cropped ?? bitmap, app.Name);
            }, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            AddLog($"Icône de {app.Name} non récupérée : {e.Message}");
        }
        tile.SetApp(app, iconPath);
    }

    private bool LoadProfile()
    {
        try
        {
            _profile = _store.Load();
            var editor = new EditorViewModel(_profile);
            editor.BrightnessChanged += _deck.SetBrightness;
            editor.ShowObs(_obs.State);
            editor.ShowStats(CurrentStats());
            Editor = editor;
            ProfileError = null;
            return true;
        }
        catch (Exception e)
        {
            // L'éditeur déjà ouvert reste utilisable avec ce qu'il contient
            ProfileError = e.Message;
            AddLog($"Profil illisible : {e.Message}");
            return false;
        }
    }

    private void ShowStatus(DeckStatus status)
    {
        (StatusText, StatusBrush) = status.State switch
        {
            DeckState.Connected => ("Connecté", ConnectedBrush),
            DeckState.Syncing => ("Envoi du profil…", BusyBrush),
            DeckState.Updating => ("Mise à jour du firmware…", BusyBrush),
            _ => ("Recherche de l'appareil…", OfflineBrush),
        };
        IsUnknownBoard = status.UnknownBoard;
        IsMissingDriver = status.Usb == UsbProblem.MissingDriver;
        IsBadConnection = status.Usb == UsbProblem.BadConnection;
        IsConnected = status.State is DeckState.Connected or DeckState.Syncing;
        // Pendant le redémarrage qui suit une mise à jour, on garde la dernière version connue
        if (status.Info is not null || status.State == DeckState.Searching) Updates.ShowDevice(status.Info);
        DeviceText = status.Info is not null ? $"{status.Port} · firmware {status.Info.Fw}"
            : status.State == DeckState.Updating ? "Redémarrage de l'appareil" : "Non connecté";
    }

    public void AddLog(string message)
    {
        LastLog = message;
        LogLines.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
        if (LogLines.Count > MaxLogLines) LogLines.RemoveAt(LogLines.Count - 1);
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _statsTimer.Stop();
        await _deck.DisposeAsync();
        await _obs.DisposeAsync();
        await _twitch.DisposeAsync();
    }
}
