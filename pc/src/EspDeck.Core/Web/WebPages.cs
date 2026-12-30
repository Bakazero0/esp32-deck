using System.Diagnostics;
using System.Text;
using System.Text.Json;
using EspDeck.Core.Profiles;
using EspDeck.Core.Protocol;

namespace EspDeck.Core.Web;

/// <summary>
/// Pages web du profil, recopiées sur l'écran de la carte (firmware 0.7.0 et suivants).
/// Quand l'appareil affiche une page web, son onglet (dans un Edge sans fenêtre) envoie ses images : seulement
/// ce qui change, avec le décalage du défilement. Les gestes de l'écran reviennent à l'onglet.
/// </summary>
public sealed class WebPages : IAsyncDisposable
{
    public const int Quality = 70;
    private const int ChunkData = FrameCodec.MaxChunk - 10;
    private static readonly TimeSpan ShownTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Sans page web affichée pendant ce temps, le navigateur est fermé (il se relance au besoin).</summary>
    public static readonly TimeSpan IdleClose = TimeSpan.FromMinutes(15);

    private readonly Func<Profile> _profile;
    private readonly string _browserProfile;
    private readonly string? _browserPath;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, (WebTab Tab, string Url)> _tabs = [];

    private DeckLink? _link;
    private bool _supported;
    private volatile string? _devicePage;  // page affichée par l'appareil, si on la connaît
    private volatile string? _exited;      // page web quittée par un appui long : pas rouverte tant qu'on n'y revient pas
    private volatile bool _paused;
    private volatile bool _login;
    private bool _warnedOld, _warnedBrowser;

    private WebBrowser? _browser;
    private string? _activePage;
    private WebTab? _active;
    private CancellationTokenSource? _pump;
    private DateTime _lastActive = DateTime.UtcNow;

    // Pompe des images
    private WebFrame? _latest;
    private readonly SemaphoreSlim _newFrame = new(0, 1);
    private readonly SemaphoreSlim _shown = new(0, 1);
    private volatile bool _shownFailed;
    private ushort _frameId;

    /// <param name="browserProfile">Dossier du navigateur : cookies et connexions aux sites.</param>
    /// <param name="browserPath">Edge ou Chrome ; par défaut, celui qui est installé.</param>
    public WebPages(Func<Profile> profile, string browserProfile, Action<string> log, string? browserPath = null)
    {
        _profile = profile;
        _browserProfile = browserProfile;
        _log = log;
        _browserPath = browserPath ?? WebBrowser.Find();
    }

    /// <summary>Edge ou Chrome est installé.</summary>
    public bool Available => _browserPath is not null;

    /// <summary>Page web en cours d'envoi vers l'appareil, ou null.</summary>
    public string? ActivePage => _activePage;

    // --- Appelé par la liaison avec l'appareil ---

    public void Attach(DeckLink link, DeckInfo info)
    {
        _link = link;
        _supported = info.HasWeb;
        _devicePage = null;
        _exited = null;
        Changed();
    }

    public void Detach()
    {
        _link = null;
        Changed();
    }

    /// <summary>L'appareil vient d'afficher cette page (navigation sur l'écran, page automatique ou rechargement).</summary>
    public void DevicePage(string? page)
    {
        _devicePage = page;
        _exited = null; // revenir sur la page, ou la toucher, la rouvre
        _resync = true; // même page : l'appareil a quitté l'affichage web en la redessinant
        Changed();
    }

    /// <summary>Écran en veille : on n'envoie plus rien ; au réveil, la page revient en entier.</summary>
    public void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        Changed();
    }

    /// <summary>Message WEB_EVENT de l'appareil.</summary>
    public void OnEvent(byte[] payload)
    {
        JsonElement e;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            e = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return;
        }
        var tab = _active;
        int Int(string name) => e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 0;
        switch (e.TryGetProperty("ev", out var ev) ? ev.GetString() : null)
        {
            case "shown":
                _shownFailed = e.TryGetProperty("err", out _);
                if (_shown.CurrentCount == 0) _shown.Release();
                break;
            case "scroll":
                if (tab is not null) _ = Quietly(tab.ScrollAsync(Int("dy"), Int("x"), Int("y"), Int("dx")));
                break;
            case "tap":
                if (tab is not null) _ = Quietly(tab.TapAsync(Int("x"), Int("y")));
                break;
            case "exit":
                _exited = _devicePage;
                Changed();
                break;
        }
    }

    /// <summary>Appelé régulièrement : suit les changements du profil et ferme le navigateur inutilisé.</summary>
    public void Tick() => Changed();

    // --- Connexion à un site ---

    /// <summary>
    /// Ouvre une vraie fenêtre d'Edge, sur le même profil que les pages, pour se connecter à un site.
    /// Les pages sont suspendues jusqu'à <paramref name="done"/>, puis la fenêtre est fermée si elle est encore ouverte.
    /// </summary>
    public async Task<bool> LoginAsync(string url, Task done)
    {
        if (_browserPath is null) return false;
        _login = true;
        await ReconcileAsync();
        await _gate.WaitAsync();
        try
        {
            await CloseBrowserAsync(); // le profil ne se partage pas entre deux navigateurs
        }
        finally
        {
            _gate.Release();
        }
        Process? window = null;
        try
        {
            window = WebBrowser.OpenWindow(_browserPath, _browserProfile, url);
            if (window is null) return false;
            await Task.WhenAny(done, window.WaitForExitAsync());
            if (!window.HasExited)
            {
                window.CloseMainWindow();
                if (!window.WaitForExit(5000)) window.Kill(entireProcessTree: true);
            }
            return true;
        }
        finally
        {
            window?.Dispose();
            _login = false;
            Changed();
        }
    }

    // --- Choix de la page à envoyer ---

    private void Changed() => _ = ReconcileAsync();

    /// <summary>Page web à envoyer maintenant, ou null.</summary>
    private (PageDef Page, string Url)? Wanted()
    {
        if (_link is null || _link.IsClosed || !_supported || _paused || _login) return null;
        var page = _profile().FindPage(_devicePage);
        if (page?.Web is not { } web || page.Id == _exited) return null;
        return WebPageSettings.Normalize(web.Url) is { } url ? (page, url) : null;
    }

    private async Task ReconcileAsync()
    {
        if (!await _gate.WaitAsync(0))
        {
            // Une mise à jour est en cours : on refera le point juste après
            _again = true;
            return;
        }
        try
        {
            do
            {
                _again = false;
                await ReconcileCoreAsync();
            } while (_again);
        }
        catch (Exception e) when (e is CdpException or DeckException or HttpRequestException or IOException
                                      or OperationCanceledException or System.Net.WebSockets.WebSocketException or JsonException)
        {
            _log($"Page web : {e.Message}");
            await StopPumpAsync();
            _activePage = null;
            _active = null;
            if (_browser is { HasExited: true }) await CloseBrowserAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private volatile bool _again;
    private volatile bool _resync;

    private async Task ReconcileCoreAsync()
    {
        var profile = _profile();
        bool resync = _resync;
        _resync = false;
        var wanted = Wanted();

        if (_link is { IsClosed: false } && !_supported && !_warnedOld && profile.FindPage(_devicePage)?.IsWeb == true)
        {
            _warnedOld = true;
            _log("Page web : le firmware de l'appareil est trop ancien, mettez-le à jour (0.7.0 ou plus récent)");
        }

        // Onglets de pages supprimées ou dont l'adresse a changé
        foreach (var (id, (tab, url)) in _tabs.ToList())
        {
            var page = profile.FindPage(id);
            if (page?.Web is { } web && WebPageSettings.Normalize(web.Url) == url) continue;
            if (tab == _active) await StopPumpAsync();
            _tabs.Remove(id);
            await Quietly(tab.DisposeAsync().AsTask());
        }

        if (wanted is { } w && w.Page.Id == _activePage && _active is not null && !resync)
        {
            _lastActive = DateTime.UtcNow;
            if (Math.Abs(_active.Zoom - Zoom(w.Page)) > 0.001) await _active.SetZoomAsync(Zoom(w.Page));
            return;
        }

        if (_activePage is not null)
        {
            await StopPumpAsync();
            _log($"Page web « {profile.FindPage(_activePage)?.Name ?? _activePage} » : envoi arrêté");
            _activePage = null;
            _active = null;
            _lastActive = DateTime.UtcNow;
        }

        if (wanted is not { } next)
        {
            bool anyWeb = profile.Pages.Any(p => p.IsWeb);
            if (_browser is not null && (!anyWeb || DateTime.UtcNow - _lastActive > IdleClose)) await CloseBrowserAsync();
            return;
        }

        if (_browserPath is null)
        {
            if (!_warnedBrowser) _log("Page web : Microsoft Edge (ou Google Chrome) est introuvable sur ce PC");
            _warnedBrowser = true;
            return;
        }
        if (_browser is { HasExited: true }) await CloseBrowserAsync();
        _browser ??= await WebBrowser.StartAsync(_browserPath, _browserProfile);

        if (!_tabs.TryGetValue(next.Page.Id, out var entry))
        {
            var tab = await _browser.NewTabAsync(Zoom(next.Page));
            await tab.NavigateAsync(next.Url);
            entry = (tab, next.Url);
            _tabs[next.Page.Id] = entry;
        }
        else if (Math.Abs(entry.Tab.Zoom - Zoom(next.Page)) > 0.001)
        {
            await entry.Tab.SetZoomAsync(Zoom(next.Page));
        }

        var link = _link!;
        var answer = await link.RequestAsync(FrameType.WebShow, "{\"show\":true}"u8.ToArray(), attempts: 2, timeout: TimeSpan.FromSeconds(1));
        if (DeckClient.FromJson<Ack>(answer.Payload) is { Ok: false } refused)
        {
            _log($"Page web refusée par l'appareil ({refused.Err})");
            return;
        }
        _active = entry.Tab;
        _activePage = next.Page.Id;
        _lastActive = DateTime.UtcNow;
        StartPump(entry.Tab, link);
        await entry.Tab.StartScreencastAsync(Quality, png: true);
        // Première image tout de suite, même si la page ne bouge pas
        var first = await entry.Tab.CaptureAsync(png: true);
        Offer(new WebFrame(first, WebBrowser.Size, WebBrowser.Size, 0, DateTime.UtcNow));
        _log($"Page web « {next.Page.Name} » affichée sur l'appareil");
    }

    private static double Zoom(PageDef page) => Math.Clamp(page.Web?.Zoom ?? 1, WebPageSettings.MinZoom, WebPageSettings.MaxZoom);

    private sealed record Ack(bool Ok, string? Err);

    // --- Envoi des images ---

    private Action<WebFrame>? _onFrame;
    private WebTab? _pumpTab;

    private void StartPump(WebTab tab, DeckLink link)
    {
        _latest = null;
        _onFrame = Offer;
        _pumpTab = tab;
        tab.Frame += _onFrame;
        var cts = new CancellationTokenSource();
        _pump = cts;
        _ = Task.Run(() => PumpAsync(link, cts.Token));
    }

    private void Offer(WebFrame frame)
    {
        Interlocked.Exchange(ref _latest, frame);
        try
        {
            if (_newFrame.CurrentCount == 0) _newFrame.Release();
        }
        catch (SemaphoreFullException)
        {
            // déjà signalé
        }
    }

    private async Task StopPumpAsync()
    {
        if (_pumpTab is { } tab)
        {
            if (_onFrame is not null) tab.Frame -= _onFrame;
            await Quietly(tab.StopScreencastAsync());
        }
        _pumpTab = null;
        _onFrame = null;
        if (_pump is { } cts)
        {
            await cts.CancelAsync();
            cts.Dispose();
        }
        _pump = null;
    }

    /// <summary>Une seule image à la fois vers l'appareil : la suivante part quand il a affiché celle-ci.</summary>
    private async Task PumpAsync(DeckLink link, CancellationToken ct)
    {
        Screen? shown = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _newFrame.WaitAsync(ct);
                if (Interlocked.Exchange(ref _latest, null) is not { } frame) continue;
                var next = Screen.Decode(frame.Data);
                if (next is null) continue;
                var update = ScreenDiff.Compute(shown, next);
                if (update.IsEmpty)
                {
                    next.Dispose();
                    continue;
                }
                var message = ScreenDiff.Encode(next, update, Quality);
                while (_shown.CurrentCount > 0) await _shown.WaitAsync(ct); // confirmation en retard d'une image précédente
                _shownFailed = false;
                Send(link, message);
                bool ok = await _shown.WaitAsync(ShownTimeout, ct) && !_shownFailed;
                shown?.Dispose();
                // Sans confirmation, on ne sait plus ce qu'affiche l'appareil : image complète la prochaine fois
                shown = ok ? next : null;
                if (!ok) next.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            // page quittée
        }
        catch (DeckException)
        {
            // liaison perdue : elle se refera
        }
        finally
        {
            shown?.Dispose();
        }
    }

    /// <summary>WEB_FRAME : u16 numéro de l'image, u32 taille totale, u32 position, puis les données.</summary>
    private void Send(DeckLink link, byte[] message)
    {
        var id = ++_frameId;
        var chunk = new byte[10 + ChunkData];
        for (int offset = 0; offset < message.Length; offset += ChunkData)
        {
            int n = Math.Min(ChunkData, message.Length - offset);
            BitConverter.TryWriteBytes(chunk.AsSpan(0, 2), id);
            BitConverter.TryWriteBytes(chunk.AsSpan(2, 4), message.Length);
            BitConverter.TryWriteBytes(chunk.AsSpan(6, 4), offset);
            message.AsSpan(offset, n).CopyTo(chunk.AsSpan(10));
            link.Send(FrameType.WebFrame, chunk.AsSpan(0, 10 + n));
        }
    }

    private async Task CloseBrowserAsync()
    {
        await StopPumpAsync();
        _active = null;
        _activePage = null;
        _tabs.Clear();
        if (_browser is { } browser)
        {
            _browser = null;
            await Quietly(browser.DisposeAsync().AsTask());
        }
    }

    private static async Task Quietly(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception e) when (e is CdpException or OperationCanceledException or HttpRequestException
                                      or System.Net.WebSockets.WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            // onglet ou navigateur fermé entre-temps
        }
    }

    public async ValueTask DisposeAsync()
    {
        _link = null;
        await _gate.WaitAsync();
        try
        {
            await CloseBrowserAsync();
        }
        finally
        {
            _gate.Release();
        }
    }
}
