using EspDeck.Core.Actions;
using EspDeck.Core.Obs;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;
using EspDeck.Core.Protocol;
using EspDeck.Core.Sync;
using EspDeck.Core.Timers;

namespace EspDeck.Core;

public enum DeckState { Searching, Syncing, Connected, Updating }

/// <param name="UnknownBoard">Une carte est branchée mais ne répond pas comme un deck.</param>
/// <param name="UnknownBoard">Une carte CH340 répond, mais sans le firmware du deck.</param>
/// <param name="Usb">Pendant la recherche : ce qui empêche peut-être la carte d'apparaître.</param>
public sealed record DeckStatus(DeckState State, string? Port = null, DeckInfo? Info = null, bool UnknownBoard = false,
                                UsbProblem Usb = UsbProblem.None);

/// <summary>
/// Trouve l'appareil, garde la connexion (PING toutes les 2 s), lui envoie le profil
/// et exécute les actions des touches. Se reconnecte tout seul si la carte est débranchée.
/// </summary>
/// <param name="stats">Valeurs de la page de statistiques, recalculées à chaque tour de boucle.</param>
public sealed class DeckService(Func<Profile> currentProfile, ActionRunner actions, Func<ObsState>? obsState = null,
    Func<IReadOnlyDictionary<string, StatItem>>? stats = null, Func<TimerState>? timerState = null,
    Func<IReadOnlyDictionary<string, AudioApp>>? volumes = null, ScreenSleep? sleep = null, AutoPages? autoPages = null,
    Func<NowPlaying?>? nowPlaying = null, Web.WebPages? web = null) : IAsyncDisposable
{
    private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ForegroundInterval = TimeSpan.FromMilliseconds(300);

    // L'appareil revient seul à l'ancien firmware au bout de 60 s si le nouveau ne répond pas
    private static readonly TimeSpan RebootDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RebootTimeout = TimeSpan.FromSeconds(100);

    private sealed record FirmwareJob(byte[] Image, string Version, IProgress<double>? Progress)
    {
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public DateTime Deadline { get; set; }
    }

    private CancellationTokenSource _cts = new();
    private Task? _loop;
    private volatile bool _syncRequested;
    private FirmwareJob? _firmware;  // mise à jour demandée, pas encore commencée
    private FirmwareJob? _rebooting; // firmware envoyé, on attend que l'appareil revienne
    private int _brightness = -1; // réglage en attente d'envoi, -1 = aucun
    private int _wakeBrightness = -1; // dernier réglage demandé, -1 = celui du profil
    private volatile bool _asleep; // écran de l'appareil en veille
    private volatile bool _screenOff; // en veille, éteint ou horloge : un appui sert seulement à le rallumer
    private SleepMode? _sleepMode;    // veille montrée sur l'appareil, null = allumé
    private int _reapplySleep;        // 1 : l'appareil a remis sa luminosité (nouvelle configuration)
    private string _clockSent = "";   // heure et date affichées par l'horloge
    private bool _clockMissingLogged;
    private Dictionary<string, ButtonLook> _sentLooks = []; // retours d'état affichés par l'appareil
    private Dictionary<string, StatItem> _sentStats = []; // statistiques affichées par l'appareil
    private IReadOnlyDictionary<string, string> _mutedIcons = new Dictionary<string, string>();
    private DeckStatus _status = new(DeckState.Searching);
    private readonly System.Collections.Concurrent.ConcurrentQueue<DeviceJob> _jobs = new();

    public DeckStatus Status => _status;

    /// <summary>Port à essayer en premier (dernier port utilisé).</summary>
    public string? PreferredPort { get; set; }

    public event Action<DeckStatus>? StatusChanged;
    public event Action<string>? Log;

    public void Start()
    {
        if (_loop is not null) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    /// <summary>Se déconnecte et libère le port série, jusqu'au prochain <see cref="Start"/>.</summary>
    /// <returns>False si le service ne tournait pas.</returns>
    public async Task<bool> StopAsync()
    {
        if (_loop is not { } loop) return false;
        await _cts.CancelAsync();
        await loop;
        _cts.Dispose();
        _loop = null;
        SetStatus(new DeckStatus(DeckState.Searching));
        return true;
    }

    /// <summary>Renvoie le profil à l'appareil (après une modification).</summary>
    public void RequestSync() => _syncRequested = true;

    /// <summary>Règle la luminosité tout de suite, sans modifier le profil. Seule la dernière valeur compte.</summary>
    public void SetBrightness(int percent)
    {
        percent = Math.Clamp(percent, 5, 100);
        _wakeBrightness = percent;
        Interlocked.Exchange(ref _brightness, percent);
    }

    /// <summary>L'écran de l'appareil est en veille (éteint ou baissé).</summary>
    public bool IsAsleep => _asleep;

    public event Action<bool>? SleepChanged;

    /// <summary>Position touchée sur la mire de diagnostic.</summary>
    public event Action<int, int>? DiagTouched;

    /// <summary>Fait quelque chose sur l'appareil connecté, entre deux tours de la liaison.</summary>
    public Task<T> OnDeviceAsync<T>(Func<DeckClient, CancellationToken, Task<T>> work)
    {
        if (_status.State is not (DeckState.Connected or DeckState.Syncing)) throw new DeckException("appareil non connecté");
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _jobs.Enqueue(new DeviceJob(async (client, ct) =>
        {
            try
            {
                done.TrySetResult(await work(client, ct));
            }
            catch (Exception e)
            {
                done.TrySetException(e);
                if (client.Link.IsClosed || e is OperationCanceledException) throw; // la liaison se refait
            }
        }, () => done.TrySetException(new DeckException("connexion perdue"))));
        return done.Task;
    }

    private sealed record DeviceJob(Func<DeckClient, CancellationToken, Task> Run, Action Cancel);

    private void CancelJobs()
    {
        while (_jobs.TryDequeue(out var job)) job.Cancel();
    }
    /// <summary>
    /// Envoie un firmware et attend que l'appareil ait redémarré dessus.
    /// Échoue si l'appareil est revenu à l'ancienne version.
    /// </summary>
    public async Task UpdateFirmwareAsync(byte[] image, string version, IProgress<double>? progress = null)
    {
        if (_status.State is not (DeckState.Connected or DeckState.Syncing)) throw new DeckException("appareil non connecté");
        var job = new FirmwareJob(image, version, progress);
        if (Interlocked.CompareExchange(ref _firmware, job, null) is not null) throw new DeckException("mise à jour déjà en cours");
        await job.Done.Task;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await ConnectLoopAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // arrêt demandé
        }
        finally
        {
            CancelJobs();
            Interlocked.Exchange(ref _firmware, null)?.Done.TrySetCanceled();
            Interlocked.Exchange(ref _rebooting, null)?.Done.TrySetCanceled();
        }
    }

    private async Task ConnectLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            SetStatus(_rebooting is null ? new DeckStatus(DeckState.Searching, UnknownBoard: _status.UnknownBoard, Usb: _status.Usb) : new DeckStatus(DeckState.Updating));
            var found = await FindDeviceAsync(ct);
            if (found is null)
            {
                if (_rebooting is null && !ct.IsCancellationRequested)
                {
                    bool unknown = PlatformServices.BoardPorts().Count > 0;
                    SetStatus(new DeckStatus(DeckState.Searching, UnknownBoard: unknown,
                                             Usb: unknown ? UsbProblem.None : PlatformServices.UsbProblem()));
                }
                if (_rebooting is { } lost && DateTime.UtcNow > lost.Deadline)
                {
                    _rebooting = null;
                    lost.Done.TrySetException(new DeckException("l'appareil ne répond plus ; débranchez-le puis rebranchez-le"));
                }
                await Delay(_rebooting is null ? RetryDelay : TimeSpan.FromSeconds(1), ct);
                continue;
            }

            var (link, info) = found.Value;
            if (_rebooting is { } job)
            {
                _rebooting = null;
                if (info.Fw == job.Version) job.Done.TrySetResult();
                else job.Done.TrySetException(new DeckException($"la version {job.Version} n'a pas démarré, l'appareil est revenu à la {info.Fw}"));
            }
            using (link)
            {
                var client = new DeckClient(link);
                SetAsleep(false); // l'appareil démarre allumé
                autoPages?.Reset(null); // page affichée inconnue
                link.EventReceived += frame => OnDeviceEvent(frame);
                if (info.Proto == DeckClient.ProtocolVersion) web?.Attach(link, info);
                PreferredPort = link.PortName;
                WriteLog($"Appareil trouvé sur {link.PortName} (firmware {info.Fw})");

                try
                {
                    if (info.Proto != DeckClient.ProtocolVersion)
                    {
                        WriteLog($"Protocole {info.Proto} non pris en charge : mettre à jour le firmware");
                        SetStatus(new DeckStatus(DeckState.Connected, link.PortName, info));
                        await KeepAliveAsync(client, null, ct);
                        continue;
                    }
                    info = info with { ConfigSha256 = await SyncAsync(client, info, firstTime: true, ct) };
                    SetStatus(new DeckStatus(DeckState.Connected, link.PortName, info));
                    await KeepAliveAsync(client, info, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    CancelJobs();
                    Interlocked.Exchange(ref _firmware, null)?.Done.TrySetException(new DeckException($"connexion perdue ({e.Message})"));
                    WriteLog($"Connexion perdue : {e.Message}");
                }
                finally
                {
                    web?.Detach();
                }
            }
        }
    }

    private async Task KeepAliveAsync(DeckClient client, DeckInfo? info, CancellationToken ct)
    {
        var nextPing = DateTime.UtcNow;
        var nextForeground = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            if (_firmware is { } job)
            {
                if (await SendFirmwareAsync(client, job, ct)) return; // redémarrage : il faut se reconnecter
                SetStatus(_status with { State = DeckState.Connected });
            }
            if (_syncRequested && info is not null)
            {
                info = info with { ConfigSha256 = await SyncAsync(client, info, firstTime: false, ct) };
                SetStatus(_status with { State = DeckState.Connected });
            }
            while (_jobs.TryDequeue(out var deviceJob)) await deviceJob.Run(client, ct);
            if (info is not null) await UpdateBrightnessAsync(client, info, ct);

            if (info is not null && autoPages is not null && DateTime.UtcNow >= nextForeground)
            {
                nextForeground = DateTime.UtcNow + ForegroundInterval;
                await ShowAutoPageAsync(client, ct);
            }

            if (web is not null)
            {
                web.SetPaused(_screenOff);
                web.Tick();
            }
            if (info is not null) await SendLooksAsync(client, ct);
            if (info is { HasStats: true }) await SendStatsAsync(client, ct);

            if (DateTime.UtcNow >= nextPing)
            {
                await client.PingAsync(ct);
                nextPing = DateTime.UtcNow + PingInterval;
            }
            await Delay(TimeSpan.FromMilliseconds(100), ct);
        }
    }

    /// <summary>Réglage demandé depuis l'application, ou entrée et sortie de veille.</summary>
    private async Task UpdateBrightnessAsync(DeckClient client, DeckInfo info, CancellationToken ct)
    {
        bool sleepy = sleep?.ShouldSleep() ?? false;
        SleepMode? mode = sleepy ? ModeFor(sleep!.Settings.Mode, info) : null;
        int pending = Interlocked.Exchange(ref _brightness, -1);
        bool reapply = Interlocked.Exchange(ref _reapplySleep, 0) == 1;
        if (mode != _sleepMode || reapply && mode is not null)
        {
            var was = _sleepMode;
            if (was == SleepMode.Clock && mode != SleepMode.Clock)
            {
                await client.SetClockAsync(null, ct: ct);
                _clockSent = "";
            }
            _sleepMode = mode;
            _screenOff = mode is SleepMode.Off or SleepMode.Clock;
            await client.SetBrightnessAsync(mode is { } m ? SleepSettings.LevelOf(m) : AwakeBrightness(), ct);
            if (was is null != mode is null)
            {
                _asleep = mode is not null;
                WriteLog(mode switch
                {
                    SleepMode.Off => "Écran de l'appareil éteint (veille)",
                    SleepMode.Dim => "Écran de l'appareil baissé (veille)",
                    SleepMode.Clock => "Horloge affichée sur l'appareil (veille)",
                    _ => "Écran de l'appareil rallumé",
                });
                SleepChanged?.Invoke(_asleep);
            }
        }
        else if (pending >= 0 && mode is null)
        {
            await client.SetBrightnessAsync(pending, ct);
        }

        if (mode == SleepMode.Clock)
        {
            var (time, date) = ClockText(DateTime.Now);
            if (time + date != _clockSent)
            {
                await client.SetClockAsync(time, date, ct);
                _clockSent = time + date;
            }
        }
    }

    /// <summary>Sans horloge dans le firmware (avant 0.6.0), l'écran s'éteint.</summary>
    private SleepMode ModeFor(SleepMode wanted, DeckInfo info)
    {
        if (wanted != SleepMode.Clock || info.HasClock) return wanted;
        if (!_clockMissingLogged) WriteLog("L'horloge de veille demande le firmware 0.6.0 : écran éteint à la place");
        _clockMissingLogged = true;
        return SleepMode.Off;
    }

    private static readonly System.Globalization.CultureInfo French = new("fr-FR");

    /// <summary>Heure et date affichées par l'horloge, par exemple « 21:47 » et « lundi 21 décembre ».</summary>
    public static (string Time, string Date) ClockText(DateTime local) =>
        (local.ToString("HH:mm", French), local.ToString("dddd d MMMM", French));

    /// <summary>Page liée au programme au premier plan.</summary>
    private async Task ShowAutoPageAsync(DeckClient client, CancellationToken ct)
    {
        var profile = currentProfile();
        if (autoPages!.Update(profile) is not { } page) return;
        try
        {
            await client.ShowPageAsync(page, ct);
            web?.DevicePage(page);
            WriteLog($"Page « {profile.FindPage(page)?.Name ?? page} » affichée");
        }
        catch (DeckException e) when (!client.Link.IsClosed)
        {
            WriteLog($"Page « {page} » non affichée : {e.Message}"); // profil pas encore envoyé
        }
    }

    private int AwakeBrightness() => _wakeBrightness >= 0 ? _wakeBrightness : Math.Clamp(currentProfile().Brightness, 5, 100);

    /// <returns>False si l'appareil a refusé le firmware : il reste connecté sur la version actuelle.</returns>
    private async Task<bool> SendFirmwareAsync(DeckClient client, FirmwareJob job, CancellationToken ct)
    {
        SetStatus(_status with { State = DeckState.Updating });
        WriteLog($"Envoi du firmware {job.Version}");
        try
        {
            await client.UpdateFirmwareAsync(job.Image, job.Version, job.Progress, ct);
        }
        catch (DeckException e) when (!client.Link.IsClosed)
        {
            _firmware = null;
            job.Done.TrySetException(e);
            return false;
        }
        job.Deadline = DateTime.UtcNow + RebootTimeout;
        _rebooting = job;
        _firmware = null;
        await Delay(RebootDelay, ct); // sinon l'ancien firmware pourrait encore répondre
        return true;
    }

    private async Task<(DeckLink, DeckInfo)?> FindDeviceAsync(CancellationToken ct)
    {
        var ports = PlatformServices.CandidatePorts().ToList();
        if (PreferredPort is not null && ports.Remove(PreferredPort)) ports.Insert(0, PreferredPort);

        foreach (var port in ports)
        {
            DeckLink link;
            try
            {
                link = DeckLink.Open(port);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                continue; // port occupé ou absent
            }

            bool isDeck = false;
            try
            {
                var info = await new DeckClient(link).HelloAsync(attempts: 2, TimeSpan.FromMilliseconds(500), ct);
                isDeck = info.Board == "4848S040";
                if (isDeck) return (link, info);
            }
            catch (DeckException)
            {
                // pas notre appareil
            }
            finally
            {
                if (!isDeck) link.Dispose();
            }
        }
        return null;
    }

    /// <summary>Envoie le profil s'il diffère de celui de l'appareil. Renvoie l'empreinte de la configuration en place.</summary>
    private async Task<string> SyncAsync(DeckClient client, DeckInfo info, bool firstTime, CancellationToken ct)
    {
        _syncRequested = false;
        var profile = currentProfile();
        var bundle = DeviceBundle.Build(profile);
        foreach (var warning in bundle.Warnings) WriteLog("Attention : " + warning);

        _mutedIcons = bundle.MutedIcons;

        // Même à configuration égale, il peut manquer une icône de retour d'état
        bool sameConfig = info.ConfigSha256 == bundle.ConfigSha256;
        if (!sameConfig) SetStatus(_status with { State = DeckState.Syncing });
        var existing = (await client.ListFilesAsync(DeviceBundle.IconDir, ct)).Select(f => f.Path).ToHashSet();
        int sent = 0;
        foreach (var (path, data) in bundle.Files)
        {
            if (path == DeviceBundle.ConfigPath || existing.Contains(path)) continue;
            await client.UploadAsync(path, data, ct: ct);
            sent++;
        }
        if (!sameConfig)
        {
            await client.UploadAsync(DeviceBundle.ConfigPath, bundle.Config, ct: ct);
            await client.ReloadAsync(ct); // efface aussi les retours d'état et remet la luminosité du profil
            autoPages?.Reset(profile.StartPage);
            web?.DevicePage(profile.StartPage);
            Interlocked.Exchange(ref _reapplySleep, 1);
            _sentLooks = [];
            _sentStats = [];
        }
        else if (firstTime)
        {
            // Retours d'état laissés par une session précédente. Pas de RELOAD : il ramène à la page de départ
            foreach (var button in profile.Pages.SelectMany(p => p.Buttons))
                await client.SetStateAsync(new ButtonState(button.Id, Clear: true), ct);
            _sentLooks = [];
            _sentStats = [];
        }

        // Icônes qui ne servent plus : on libère la place
        foreach (var orphan in existing.Where(p => !bundle.Files.ContainsKey(p)))
            await client.DeleteFileAsync(orphan, ct);

        WriteLog(sameConfig && sent == 0
            ? "Profil déjà à jour sur l'appareil"
            : $"Profil envoyé ({sent} icône(s) nouvelle(s))");
        return bundle.ConfigSha256;
    }

    /// <summary>Envoie les retours d'état qui ont changé.</summary>
    private async Task SendLooksAsync(DeckClient client, CancellationToken ct)
    {
        if (obsState is null && timerState is null && volumes is null && nowPlaying is null) return;
        var looks = ButtonLooks.Compute(currentProfile(), obsState?.Invoke() ?? new ObsState(), DateTime.UtcNow, timerState?.Invoke(),
                                        volumes?.Invoke(), nowPlaying?.Invoke());
        foreach (var id in _sentLooks.Keys.Except(looks.Keys).ToList())
        {
            await client.SetStateAsync(new ButtonState(id, Clear: true), ct);
            _sentLooks.Remove(id);
        }
        foreach (var (id, look) in looks)
        {
            if (_sentLooks.GetValueOrDefault(id) == look) continue;
            // Champs vides : libellé et icône d'origine
            var icon = look.MutedIcon ? _mutedIcons.GetValueOrDefault(id, "") : "";
            await client.SetStateAsync(new ButtonState(id, look.Style, look.Label ?? "", icon), ct);
            _sentLooks[id] = look;
        }
    }

    /// <summary>Envoie, en une fois, les statistiques qui ont changé. Seulement si le profil a une page pour elles.</summary>
    private async Task SendStatsAsync(DeckClient client, CancellationToken ct)
    {
        if (stats is null || !currentProfile().Pages.Any(p => p.IsStats)) return;
        var changed = stats().Values.Where(item => _sentStats.GetValueOrDefault(item.Id) != item).ToList();
        if (changed.Count == 0) return;
        await client.SetStatsAsync(changed, ct);
        foreach (var item in changed) _sentStats[item.Id] = item;
    }

    private void OnDeviceEvent(Frame frame)
    {
        switch (frame.Type)
        {
            case FrameType.Button:
                var button = DeckClient.FromJson<ButtonEvent>(frame.Payload);
                if (button is { Ev: "diag" })
                {
                    DiagTouched?.Invoke(button.X, button.Y);
                    break;
                }
                if (button is { Ev: "wake" })
                {
                    sleep?.Touched();
                    WriteLog("Horloge touchée : écran de l'appareil rallumé");
                    break;
                }
                if (button is not { Ev: "click" or "long" }) break;
                sleep?.Touched();
                if (_screenOff) WriteLog("Écran de l'appareil touché pendant la veille : rallumé sans lancer la touche");
                else RunButton(button);
                break;
            case FrameType.Page:
                sleep?.Touched();
                if (DeckClient.FromJson<PageEvent>(frame.Payload) is { Page: { Length: > 0 } shown })
                {
                    autoPages?.DevicePage(shown);
                    web?.DevicePage(shown);
                }
                WriteLog($"Page : {DeckClient.Text(frame.Payload)}");
                break;
            case FrameType.WebEvent:
                // Un geste sur la page web réveille l'écran ; pendant la veille, il ne fait rien d'autre
                bool gesture = DeckClient.FromJson<WebEventKind>(frame.Payload) is { Ev: "tap" or "scroll" };
                if (gesture) sleep?.Touched();
                if (!gesture || !_screenOff) web?.OnEvent(frame.Payload);
                break;
            case FrameType.Log:
                WriteLog($"[appareil] {DeckClient.Text(frame.Payload)}");
                break;
        }
    }

    /// <summary>
    /// Action à faire pour un événement de l'appareil ("click" ou "long"). Un appui long sans action à lui
    /// fait l'action normale : un appui un peu lent marche quand même.
    /// </summary>
    public static (DeckAction? Action, bool IsLong) ActionFor(ButtonDef button, string ev) =>
        ev == "long" && button.LongAction is not null ? (button.LongAction, true) : (button.Action, false);

    private void RunButton(ButtonEvent e)
    {
        var button = currentProfile().FindButton(e.Page, e.Btn);
        var (action, isLong) = button is null ? (null, false) : ActionFor(button, e.Ev);
        if (button is null || action is null)
        {
            WriteLog($"Touche « {button?.Label ?? e.Btn} » : aucune action");
            return;
        }
        var name = isLong ? $"« {button.Label} » (appui long)" : $"« {button.Label} »";
        // Hors du thread de lecture : une action lente ne bloque pas la liaison
        Task.Run(async () =>
        {
            try
            {
                await actions.RunAsync(action);
                WriteLog($"Touche {name}");
            }
            catch (Exception ex)
            {
                WriteLog($"Touche {name} : échec ({ex.Message})");
            }
        });
    }

    private sealed record PageEvent(string? Page);

    private sealed record WebEventKind(string? Ev);

    private void SetAsleep(bool asleep)
    {
        _sleepMode = null;
        _clockSent = "";
        _screenOff = false;
        if (_asleep == asleep) return;
        _asleep = asleep;
        SleepChanged?.Invoke(asleep);
    }

    private void SetStatus(DeckStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(status);
    }

    private void WriteLog(string message) => Log?.Invoke(message);

    private static async Task Delay(TimeSpan delay, CancellationToken ct)
    {
        try { await Task.Delay(delay, ct); } catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
