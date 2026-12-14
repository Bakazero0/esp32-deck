using EspDeck.Core.Actions;
using EspDeck.Core.Obs;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;
using EspDeck.Core.Protocol;
using EspDeck.Core.Sync;

namespace EspDeck.Core;

public enum DeckState { Searching, Syncing, Connected }

public sealed record DeckStatus(DeckState State, string? Port = null, DeckInfo? Info = null);

/// <summary>
/// Trouve l'appareil, garde la connexion (PING toutes les 2 s), lui envoie le profil
/// et exécute les actions des touches. Se reconnecte tout seul si la carte est débranchée.
/// </summary>
public sealed class DeckService(Func<Profile> currentProfile, ActionRunner actions, Func<ObsState>? obsState = null) : IAsyncDisposable
{
    private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private volatile bool _syncRequested;
    private int _brightness = -1; // réglage en attente d'envoi, -1 = aucun
    private Dictionary<string, ButtonLook> _sentLooks = []; // retours d'état affichés par l'appareil
    private IReadOnlyDictionary<string, string> _mutedIcons = new Dictionary<string, string>();
    private DeckStatus _status = new(DeckState.Searching);

    public DeckStatus Status => _status;

    /// <summary>Port à essayer en premier (dernier port utilisé).</summary>
    public string? PreferredPort { get; set; }

    public event Action<DeckStatus>? StatusChanged;
    public event Action<string>? Log;

    public void Start() => _loop ??= Task.Run(() => RunAsync(_cts.Token));

    /// <summary>Renvoie le profil à l'appareil (après une modification).</summary>
    public void RequestSync() => _syncRequested = true;

    /// <summary>Règle la luminosité tout de suite, sans modifier le profil. Seule la dernière valeur compte.</summary>
    public void SetBrightness(int percent) => Interlocked.Exchange(ref _brightness, Math.Clamp(percent, 5, 100));

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            SetStatus(new DeckStatus(DeckState.Searching));
            var found = await FindDeviceAsync(ct);
            if (found is null)
            {
                await Delay(RetryDelay, ct);
                continue;
            }

            var (link, info) = found.Value;
            using (link)
            {
                var client = new DeckClient(link);
                link.EventReceived += frame => OnDeviceEvent(frame);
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
                    WriteLog($"Connexion perdue : {e.Message}");
                }
            }
        }
    }

    private async Task KeepAliveAsync(DeckClient client, DeckInfo? info, CancellationToken ct)
    {
        var nextPing = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            if (_syncRequested && info is not null)
            {
                info = info with { ConfigSha256 = await SyncAsync(client, info, firstTime: false, ct) };
                SetStatus(_status with { State = DeckState.Connected });
            }
            int brightness = Interlocked.Exchange(ref _brightness, -1);
            if (brightness >= 0 && info is not null) await client.SetBrightnessAsync(brightness, ct);

            if (info is not null) await SendLooksAsync(client, ct);

            if (DateTime.UtcNow >= nextPing)
            {
                await client.PingAsync(ct);
                nextPing = DateTime.UtcNow + PingInterval;
            }
            await Delay(TimeSpan.FromMilliseconds(100), ct);
        }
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

            try
            {
                var info = await new DeckClient(link).HelloAsync(attempts: 2, TimeSpan.FromMilliseconds(500), ct);
                if (info.Board == "4848S040") return (link, info);
            }
            catch (DeckException)
            {
                // pas notre appareil
            }
            link.Dispose();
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
            await client.ReloadAsync(ct); // efface aussi les retours d'état
            _sentLooks = [];
        }
        else if (firstTime)
        {
            // Retours d'état laissés par une session précédente. Pas de RELOAD : il ramène à la page de départ
            foreach (var button in profile.Pages.SelectMany(p => p.Buttons))
                await client.SetStateAsync(new ButtonState(button.Id, Clear: true), ct);
            _sentLooks = [];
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
        if (obsState is null) return;
        var looks = ButtonLooks.Compute(currentProfile(), obsState(), DateTime.UtcNow);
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

    private void OnDeviceEvent(Frame frame)
    {
        switch (frame.Type)
        {
            case FrameType.Button:
                var button = DeckClient.FromJson<ButtonEvent>(frame.Payload);
                if (button is { Ev: "click" }) RunButton(button);
                break;
            case FrameType.Page:
                WriteLog($"Page : {DeckClient.Text(frame.Payload)}");
                break;
            case FrameType.Log:
                WriteLog($"[appareil] {DeckClient.Text(frame.Payload)}");
                break;
        }
    }

    private void RunButton(ButtonEvent e)
    {
        var button = currentProfile().FindButton(e.Page, e.Btn);
        if (button?.Action is null)
        {
            WriteLog($"Touche « {button?.Label ?? e.Btn} » : aucune action");
            return;
        }
        // Hors du thread de lecture : une action lente ne bloque pas la liaison
        Task.Run(async () =>
        {
            try
            {
                await actions.RunAsync(button.Action);
                WriteLog($"Touche « {button.Label} »");
            }
            catch (Exception ex)
            {
                WriteLog($"Touche « {button.Label} » : échec ({ex.Message})");
            }
        });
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

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        if (_loop is not null) await _loop;
        _cts.Dispose();
    }
}
