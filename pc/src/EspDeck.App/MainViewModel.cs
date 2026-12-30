using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EspDeck.Core;
using EspDeck.Core.Actions;
using EspDeck.Core.Diagnostics;
using EspDeck.Core.Flashing;
using EspDeck.Core.Icons;
using EspDeck.Core.Obs;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;
using EspDeck.Core.Protocol;
using EspDeck.Core.Sync;
using EspDeck.Core.Timers;
using EspDeck.Core.Twitch;
using EspDeck.Core.Updates;
using EspDeck.Core.Web;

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
    private readonly DispatcherTimer _countdownTick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly TimerFile _timerFile;
    private readonly AudioLevels? _audio;
    private readonly ScreenSleep _sleep = new(PlatformServices.CreateSessionWatcher());
    private readonly IForegroundApps? _foreground = PlatformServices.CreateForegroundApps();
    private readonly AutoPages _autoPages;
    private readonly IMediaInfo? _media = PlatformServices.CreateMediaInfo();
    private volatile NowPlaying? _playing;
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

    public MainViewModel(ProfileStore? store = null, IAppUpdater? updater = null,
                         Func<UsageSignal, CancellationToken, Task<bool>>? sendUsage = null)
    {
        _store = store ?? new ProfileStore();
        _settings = new SettingsStore(_store.Folder);
        ObsSettings = _settings.LoadObs();
        Timer.Settings = _settings.LoadTimer();
        _sleep.Settings = _settings.LoadSleep();
        ShowSleep();
        _timerFile = new TimerFile(Timer, Path.Combine(_store.Folder, "minuteur.txt"));
        _countdownTick.Tick += (_, _) => ShowTimer();
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("EspDeck");
        _http = http;
        _usage = new UsageReporter(_settings.LoadUsage, _settings.SaveUsage, sendUsage ?? ((signal, ct) => UsageSender.SendAsync(_http, signal, ct: ct)));
        var twitchHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        twitchHttp.DefaultRequestHeaders.UserAgent.ParseAdd("EspDeck");
        _twitch = new TwitchService(twitchHttp, TwitchService.DefaultClientId, _settings.LoadTwitch, _settings.SaveTwitch);
        _audio = PlatformServices.CreateAudioMixer() is { } mixer ? new AudioLevels(mixer) : null;
        _actions = new ActionRunner(PlatformServices.CreateInputSimulator(), PlatformServices.CreateWindowActivator(), _obs, Timer, _twitch, _audio);
        _autoPages = new AutoPages(_foreground);
        _web = new WebPages(() => _profile, Path.Combine(_store.Folder, "navigateur"),
                            message => Dispatcher.UIThread.Post(() => AddLog(message)));
        _deck = new DeckService(() => _profile, _actions, () => _obs.State, CurrentStats, () => Timer.State,
                                _audio is null ? null : () => _audio.Levels, _sleep, _autoPages,
                                () => _playing, _web);
        _deck.SleepChanged += _ => Dispatcher.UIThread.Post(ShowSleep);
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
        _countdownTick.Start();
        ShowTimer();
        if (_audio is not null) _ = WatchAudioAsync(_audio, _cts.Token);
        if (_media is not null) _ = WatchMediaAsync(_media, _cts.Token);
        if (Editor is not null) _deck.Start();
        _ = Updates.RunAsync(_cts.Token);
        _ = RunUsageAsync(_cts.Token);
    }

    // --- Signal d'utilisation anonyme (seulement avec l'accord de l'utilisateur) ---

    private readonly UsageReporter _usage;

    /// <summary>Le premier lancement pose la question une fois ; sans réponse, elle reviendra à la prochaine ouverture.</summary>
    public bool NeedsUsageQuestion => _usage.Consent is null;

    public bool ShareUsage
    {
        get => _usage.Consent == true;
        set
        {
            if (value == ShareUsage && _usage.Consent is not null) return;
            _usage.SetConsent(value);
            AddLog(value ? "Signal d'utilisation anonyme activé." : "Signal d'utilisation désactivé : plus rien n'est envoyé.");
            OnPropertyChanged();
            OnPropertyChanged(nameof(NeedsUsageQuestion));
            if (value) _ = SendUsageAsync(_cts.Token);
        }
    }

    /// <summary>Version du firmware si une carte est branchée, pour savoir lesquelles sont encore en service.</summary>
    private string? ConnectedFirmware => _deck.Status is { State: DeckState.Connected or DeckState.Syncing, Info: { } info } ? info.Fw : null;

    public Task<bool> SendUsageAsync(CancellationToken ct = default) => _usage.TickAsync(AppVersion, ConnectedFirmware, ct);

    // Une minute après le démarrage (le temps que la carte se connecte), puis toutes les heures ; un seul envoi par jour
    private async Task RunUsageAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
            while (true)
            {
                await SendUsageAsync(ct);
                await Task.Delay(TimeSpan.FromHours(1), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // arrêt du logiciel
        }
    }

    // --- Pages web ---

    private readonly WebPages _web;

    /// <summary>Ouvre Edge sur la page pour s'y connecter ; les pages web de l'appareil attendent <paramref name="done"/>.</summary>
    public async Task WebLoginAsync(string url, Task done)
    {
        if (!_web.Available)
        {
            AddLog("Microsoft Edge est introuvable : impossible d'ouvrir la page");
            return;
        }
        AddLog($"Connexion au site : {url}");
        if (!await _web.LoginAsync(url, done)) AddLog("La fenêtre d'Edge ne s'est pas ouverte");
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

    // --- Volume des applications ---

    /// <summary>Relit chaque seconde les niveaux : ils changent aussi depuis le mélangeur de Windows ou l'application elle-même.</summary>
    private async Task WatchAudioAsync(AudioLevels audio, CancellationToken ct)
    {
        bool reported = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var apps = await Task.Run(audio.Apps, ct);
                Dispatcher.UIThread.Post(() => Editor?.ShowAudioApps(apps));
                reported = false;
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidCastException)
            {
                if (!reported) AddLog($"Volume des applications illisible : {e.Message}");
                reported = true;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try { await Task.Delay(TimeSpan.FromSeconds(1), ct); } catch (OperationCanceledException) { return; }
        }
    }

    // --- Diagnostic ---

    /// <summary>Nouveau diagnostic de la carte, à chaque ouverture de la fenêtre.</summary>
    private readonly HttpClient _http;

    public DiagnosticViewModel CreateDiagnostic() => new(_deck, port => new SerialFlashPort(port),
        () => LogLines.Reverse().ToList(), AppVersion,
        loadBoards: ct => BoardCatalog.LoadAsync(_http, ct: ct), sendFeedback: SendFeedbackAsync);

    /// <summary>Nouveau message (bug ou idée), à chaque ouverture de la fenêtre.</summary>
    public FeedbackViewModel CreateFeedback() => new(SendFeedbackAsync, () => LogLines.Reverse().ToList(), AppVersion);

    private Task<FeedbackResult> SendFeedbackAsync(Feedback feedback, CancellationToken ct) => FeedbackSender.SendAsync(_http, feedback, ct: ct);

    private static string AppVersion => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "?";

    // --- Veille de l'écran ---

    public SleepSettings SleepSettings => _sleep.Settings;

    public bool IsSleepSupported { get; } = OperatingSystem.IsWindows();

    [ObservableProperty] private string _sleepSummary = "";

    public void ApplySleepSettings(SleepSettings settings)
    {
        _sleep.Settings = settings;
        ShowSleep();
        try
        {
            _settings.SaveSleep(settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AddLog($"Réglages de veille non enregistrés : {e.Message}");
        }
    }

    private void ShowSleep() => SleepSummary = _deck?.IsAsleep == true ? "Écran en veille" : _sleep.Settings.Summary;

    // --- Lecture en cours ---

    /// <summary>Morceau en cours, relu chaque seconde, pour la touche lecture / pause.</summary>
    private async Task WatchMediaAsync(IMediaInfo media, CancellationToken ct)
    {
        bool reported = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                _playing = await Task.Run(media.ReadAsync, ct);
                reported = false;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                // API de Windows indisponible (service arrêté, session sans lecteur…) : on réessaie plus tard
                _playing = null;
                if (!reported) Dispatcher.UIThread.Post(() => AddLog($"Lecture en cours illisible : {e.Message}"));
                reported = true;
            }
            try { await Task.Delay(TimeSpan.FromSeconds(1), ct); } catch (OperationCanceledException) { return; }
        }
    }

    // --- Minuteur ---

    public CountdownTimer Timer { get; } = new();

    /// <summary>Fichier à choisir dans la source texte d'OBS.</summary>
    public string TimerFilePath => _timerFile.Path;

    [ObservableProperty] private string _timerText = "";
    [ObservableProperty] private string _timerStatus = "Arrêté";
    [ObservableProperty] private IBrush _timerBrush = OfflineBrush;

    public void ApplyTimerSettings(TimerSettings settings)
    {
        Timer.Settings = settings;
        ShowTimer();
        try
        {
            _settings.SaveTimer(settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AddLog($"Réglages du minuteur non enregistrés : {e.Message}");
        }
    }

    /// <summary>Commande lancée depuis la fenêtre du minuteur.</summary>
    public void RunTimer(TimerCommand command, int minutes = 0)
    {
        Timer.Run(new TimerAction(command, minutes));
        ShowTimer();
    }

    private void ShowTimer()
    {
        TimerText = _timerFile.Update();
        var state = Timer.State;
        (TimerStatus, TimerBrush) = state switch
        {
            { Running: true } => ($"En cours · {TimerText}", BusyBrush),
            { Finished: true } => ($"Terminé · {TimerText}", ErrorBrush),
            { IsIdle: false } => ($"En pause · {TimerText}", OfflineBrush),
            _ => ("Arrêté", OfflineBrush),
        };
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
        Editor?.ShowTwitch(state);
        OnPropertyChanged(nameof(IsTwitchAvailable));
        (TwitchText, TwitchBrush) = state.Status switch
        {
            TwitchStatus.Linked when state.NeedsRelink => ($"Relié · {state.Login} · actions à autoriser", BusyBrush),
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

    /// <summary>Exporte le profil tel qu'il est affiché, modifications en cours comprises.</summary>
    public void ExportProfile(string path)
    {
        if (Editor is null) return;
        try
        {
            int missing = ProfilePackage.Export(Editor.Snapshot(), path);
            AddLog($"Profil exporté : {Path.GetFileName(path)}"
                   + (missing > 0 ? $" ({missing} image(s) introuvable(s), touches laissées sans image)" : ""));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AddLog($"Export impossible : {e.Message}");
        }
    }

    /// <summary>Remplace le profil par celui du fichier ; l'ancien est gardé à côté. Renvoie les touches à revoir, ou null en cas d'échec.</summary>
    public IReadOnlyList<string>? ImportProfile(string path)
    {
        try
        {
            var report = ProfilePackage.Import(path, _store);
            if (File.Exists(_store.ProfilePath))
            {
                var kept = Path.Combine(_store.Folder, $"profile-avant-import-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                File.Copy(_store.ProfilePath, kept);
                AddLog($"Ancien profil conservé : {kept}");
            }
            _store.Save(report.Profile);
            ReloadProfile();
            AddLog($"Profil importé : {Path.GetFileName(path)}");
            return report.MissingPrograms;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            AddLog($"Import impossible : {e.Message}");
            return null;
        }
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
    private Task TestButton() => TestAsync(longPress: false);

    [RelayCommand]
    private Task TestLongPress() => TestAsync(longPress: true);

    private async Task TestAsync(bool longPress)
    {
        if (Editor?.SelectedTile?.Def is not { } button || (longPress ? button.LongAction : button.Action) is not { } action) return;
        // Un raccourci part dans la fenêtre active : on laisse le temps d'aller sur la bonne
        if (action is HotkeyAction || action is MultiAction m && m.Steps.Any(s => s is HotkeyAction))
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
    public async Task UseAppAsync(ActionSlot slot, InstalledApp app)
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
        slot.SetApp(app, iconPath);
    }

    private bool LoadProfile()
    {
        try
        {
            _profile = _store.Load();
            var editor = new EditorViewModel(_profile);
            editor.BrightnessChanged += _deck.SetBrightness;
            if (_foreground is { } foreground) editor.ListRunningApps = foreground.Running;
            editor.ShowObs(_obs.State);
            editor.ShowStats(CurrentStats());
            editor.ShowTwitch(_twitch.State);
            editor.SearchCategories = async (text, ct) => await _twitch.SearchCategoriesAsync(text, ct);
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
        _countdownTick.Stop();
        await _deck.DisposeAsync();
        await _web.DisposeAsync();
        await _obs.DisposeAsync();
        await _twitch.DisposeAsync();
    }
}
