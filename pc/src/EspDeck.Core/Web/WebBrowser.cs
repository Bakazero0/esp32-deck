using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace EspDeck.Core.Web;

/// <summary>Une image de la page (PNG sans perte, ou JPEG), telle que le navigateur l'a rendue.</summary>
public sealed record WebFrame(byte[] Data, int Width, int Height, double ScrollY, DateTime At);

/// <summary>
/// Edge (ou Chrome) lancé sans fenêtre et piloté par le protocole des outils de développement.
/// Chaque page web du profil a son onglet : on la retrouve où on l'avait laissée.
/// </summary>
public sealed class WebBrowser : IAsyncDisposable
{
    public const int Size = 480;

    /// <summary>Navigateur de téléphone : les sites se mettent en version mobile, lisible en 480 px.</summary>
    public const string MobileUserAgent =
        "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";

    /// <summary>Régies publicitaires et mesures d'audience les plus courantes : bloquées avant même d'être chargées.</summary>
    public static readonly string[] BlockedUrls =
    [
        "*doubleclick.net*", "*googlesyndication.com*", "*googleadservices.com*", "*adservice.google.*", "*googletagservices.com*",
        "*amazon-adsystem.com*", "*adnxs.com*", "*pubmatic.com*", "*rubiconproject.com*", "*openx.net*", "*criteo.com*",
        "*criteo.net*", "*casalemedia.com*", "*taboola.com*", "*outbrain.com*", "*moatads.com*", "*3lift.com*",
        "*sharethrough.com*", "*smartadserver.com*", "*teads.tv*", "*yieldmo.com*", "*indexww.com*", "*lijit.com*",
        "*sovrn.com*", "*media.net*", "*adsrvr.org*", "*bidswitch.net*", "*connatix.com*", "*primis.tech*", "*aniview.com*",
        "*ex.co*", "*playwire.com*", "*venatus*", "*nitropay.com*", "*nitro-ad*", "*adsafeprotected.com*",
        "*doubleverify.com*", "*scorecardresearch.com*", "*quantserve.com*", "*hb.vntsm.com*", "*cdn.vntsm.com*",
        "*id5-sync.com*", "*id5-tech.io*", "*gumgum.com*", "*cpmstar.com*", "*zdbb.net*", "*confiant-integrations.net*",
        "*the-ozone-project.com*", "*bidpapers.com*", "*yellowblue.io*", "*nexx360.io*", "*clarity.ms*", "*google-analytics.com*",
        "*googletagmanager.com*",
    ];

    /// <summary>Emplacements de pub que le blocage laisse vides ou avec leur croix : masqués dès l'ouverture de la page.</summary>
    public static readonly string[] HiddenSelectors =
    [
        "ins.adsbygoogle", "[id^='div-gpt-ad']", "[id^='google_ads']", "iframe[src*='doubleclick']", "[id*='primis' i]",
        "[class*='primis' i]", "[class*='pgFloat']", "[id^='pogo-']", "#zdcFloatingBtn", "[id^='taboola']", "[class*='taboola']",
        "[class*='sticky-ad']", "[class*='adhesion']", "[id*='adhesion']", "[aria-label='Advertisement']",
    ];

    private readonly Process _process;
    private readonly int _port;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly List<WebTab> _tabs = [];

    public bool HasExited => _process.HasExited;

    private WebBrowser(Process process, int port)
    {
        _process = process;
        _port = port;
    }

    /// <summary>Chemin d'Edge, ou de Chrome à défaut ; null si aucun n'est installé.</summary>
    public static string? Find()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe"),
            "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
            "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <param name="profile">Dossier du navigateur : cookies et connexions y restent d'une fois à l'autre.</param>
    public static async Task<WebBrowser> StartAsync(string browserPath, string profile, CancellationToken ct = default)
    {
        // Juste après une fermeture, Edge garde son profil quelques instants : il refuse alors de démarrer (code 21)
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await StartOnceAsync(browserPath, profile, ct);
            }
            catch (ProfileBusyException) when (attempt < 8)
            {
                await Task.Delay(750, ct);
            }
        }
    }

    /// <summary>
    /// Ouvre une vraie fenêtre du navigateur sur le même profil, pour se connecter à un site.
    /// Le navigateur sans fenêtre doit être fermé avant : ils ne peuvent pas partager le profil.
    /// </summary>
    public static Process? OpenWindow(string browserPath, string profile, string url)
    {
        Directory.CreateDirectory(profile);
        var start = new ProcessStartInfo(browserPath) { UseShellExecute = false };
        foreach (var arg in new[] { $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--new-window", url })
            start.ArgumentList.Add(arg);
        return Process.Start(start);
    }

    private sealed class ProfileBusyException(string message) : CdpException(message);

    private static async Task<WebBrowser> StartOnceAsync(string browserPath, string profile, CancellationToken ct)
    {
        Directory.CreateDirectory(profile);
        await WaitProfileFreeAsync(profile, ct);
        var portFile = Path.Combine(profile, "DevToolsActivePort");
        File.Delete(portFile);
        var start = new ProcessStartInfo(browserPath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        foreach (var arg in new[]
        {
            "--headless=new", "--remote-debugging-port=0", $"--user-data-dir={profile}", "--no-first-run",
            "--no-default-browser-check", "--disable-extensions", "--mute-audio", "--hide-scrollbars",
            "--disable-background-networking", "--disable-sync", "--disable-features=Translate,MediaRouter",
            $"--window-size={Size},{Size}", "about:blank",
        }) start.ArgumentList.Add(arg);
        var process = Process.Start(start) ?? throw new CdpException("le navigateur n'a pas démarré");
        var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        process.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 } line && errors.Count < 20) errors.Enqueue(line); };
        process.OutputDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        try
        {
            // Edge écrit son port dans le dossier du profil quand il est prêt
            var deadline = DateTime.UtcNow.AddSeconds(15);
            string[] lines = [];
            while (DateTime.UtcNow < deadline)
            {
                if (process.HasExited && process.ExitCode == 21) throw new ProfileBusyException("profil du navigateur occupé");
                if (process.HasExited)
                    throw new CdpException($"le navigateur s'est arrêté au démarrage (code {process.ExitCode}) {string.Join(" | ", errors)}");
                try
                {
                    lines = File.ReadAllLines(portFile);
                    if (lines.Length >= 1 && int.TryParse(lines[0], out _)) break;
                }
                catch (IOException)
                {
                    // pas encore écrit
                }
                await Task.Delay(100, ct);
            }
            if (lines.Length == 0 || !int.TryParse(lines[0], out var port)) throw new CdpException("le navigateur ne répond pas");
            return new WebBrowser(process, port);
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            process.Dispose();
            throw;
        }
    }

    /// <summary>Un Edge qui vient de se fermer garde son profil verrouillé un court instant.</summary>
    private static async Task WaitProfileFreeAsync(string profile, CancellationToken ct)
    {
        var lockFile = Path.Combine(profile, "lockfile");
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (File.Exists(lockFile) && DateTime.UtcNow < deadline)
        {
            try
            {
                using (new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                return;
            }
            catch (IOException)
            {
                await Task.Delay(200, ct);
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    /// <summary>Nouvel onglet, réglé pour l'écran de la carte (480×480, version mobile, pubs bloquées).</summary>
    public async Task<WebTab> NewTabAsync(double zoom = 1, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"http://127.0.0.1:{_port}/json/new?about:blank");
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var target = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var session = await CdpSession.ConnectAsync(new Uri(target.GetProperty("webSocketDebuggerUrl").GetString()!), ct);
        var tab = new WebTab(this, target.GetProperty("id").GetString()!, session);
        try
        {
            await tab.SetupAsync(zoom, ct);
        }
        catch
        {
            await tab.DisposeAsync();
            throw;
        }
        lock (_tabs) _tabs.Add(tab);
        return tab;
    }

    internal async Task CloseTabAsync(WebTab tab)
    {
        lock (_tabs) _tabs.Remove(tab);
        try
        {
            using var response = await _http.GetAsync($"http://127.0.0.1:{_port}/json/close/{tab.Id}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // navigateur déjà fermé
        }
    }

    public async ValueTask DisposeAsync()
    {
        WebTab[] tabs;
        lock (_tabs) tabs = [.. _tabs];
        foreach (var tab in tabs) await tab.DetachAsync();
        // Fermeture propre par le navigateur lui-même : le profil (cookies) est bien enregistré et libéré
        try
        {
            var version = await _http.GetFromJsonAsync<JsonElement>($"http://127.0.0.1:{_port}/json/version");
            await using var root = await CdpSession.ConnectAsync(new Uri(version.GetProperty("webSocketDebuggerUrl").GetString()!), CancellationToken.None);
            await root.SendAsync("Browser.close").WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) when (e is CdpException or TimeoutException or OperationCanceledException or HttpRequestException
                                      or System.Net.WebSockets.WebSocketException or JsonException)
        {
            // déjà fermé, ou ne répond plus : on l'arrête de force ci-dessous
        }
        if (!_process.WaitForExit(5000))
        {
            try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            _process.WaitForExit(3000);
        }
        _process.Dispose();
        _http.Dispose();
    }
}

/// <summary>Un onglet : la page, ses images et les gestes qu'on lui transmet.</summary>
public sealed class WebTab : IAsyncDisposable
{
    private const int Size = WebBrowser.Size;

    private readonly WebBrowser _browser;
    private readonly CdpSession _page;
    private double _zoom = 1;
    private double _scrollY;

    public string Id { get; }

    /// <summary>Nouvelle image ; appelé hors du fil de l'interface.</summary>
    public event Action<WebFrame>? Frame;

    /// <summary>Adresses chargées par la page (pour trouver les pubs à bloquer).</summary>
    public event Action<string>? Request;

    /// <summary>L'onglet ou le navigateur s'est fermé.</summary>
    public event Action? Closed;

    public double Zoom => _zoom;

    internal WebTab(WebBrowser browser, string id, CdpSession page)
    {
        _browser = browser;
        Id = id;
        _page = page;
        _page.Event += OnEvent;
        _page.Closed += () => Closed?.Invoke();
    }

    internal async Task SetupAsync(double zoom, CancellationToken ct)
    {
        await _page.SendAsync("Page.enable", ct: ct);
        await _page.SendAsync("Network.enable", ct: ct);
        await _page.SendAsync("Network.setBlockedURLs", new { urls = WebBrowser.BlockedUrls }, ct);
        var css = string.Join(",", WebBrowser.HiddenSelectors) + "{display:none!important}";
        var script = "(() => { const s = document.createElement('style'); s.textContent = " + JsonSerializer.Serialize(css) +
                     "; (document.head || document.documentElement).appendChild(s); })()";
        await _page.SendAsync("Page.addScriptToEvaluateOnNewDocument", new { source = "document.addEventListener('DOMContentLoaded', () => " + script + ");" }, ct);
        await _page.SendAsync("Emulation.setUserAgentOverride", new { userAgent = WebBrowser.MobileUserAgent, platform = "Android" }, ct);
        await _page.SendAsync("Emulation.setTouchEmulationEnabled", new { enabled = true, maxTouchPoints = 1 }, ct);
        await _page.SendAsync("Emulation.setEmulatedMedia", new { features = new[] { new { name = "prefers-color-scheme", value = "dark" } } }, ct);
        await SetZoomAsync(zoom, ct);
    }

    /// <summary>Agrandit le contenu : la page est rendue sur une largeur plus petite, puis remise à 480 pixels.</summary>
    public async Task SetZoomAsync(double zoom, CancellationToken ct = default)
    {
        _zoom = Math.Clamp(zoom, 0.5, 2);
        await _page.SendAsync("Emulation.setDeviceMetricsOverride", new
        {
            width = (int)Math.Round(Size / _zoom), height = (int)Math.Round(Size / _zoom), deviceScaleFactor = _zoom, mobile = true,
        }, ct);
    }

    public Task NavigateAsync(string url, CancellationToken ct = default) => _page.SendAsync("Page.navigate", new { url }, ct);

    /// <summary>Le navigateur envoie ensuite une image à chaque changement de la page.</summary>
    /// <param name="png">Images sans perte : indispensable pour repérer les lignes identiques d'une image à l'autre.</param>
    public Task StartScreencastAsync(int quality = 70, bool png = true, CancellationToken ct = default) =>
        _page.SendAsync("Page.startScreencast", new { format = png ? "png" : "jpeg", quality, maxWidth = Size, maxHeight = Size, everyNthFrame = 1 }, ct);

    public Task StopScreencastAsync(CancellationToken ct = default) => _page.SendAsync("Page.stopScreencast", ct: ct);

    /// <summary>Image de la page tout de suite, sans attendre un changement.</summary>
    public async Task<byte[]> CaptureAsync(bool png = true, int quality = 70, CancellationToken ct = default)
    {
        var result = await _page.SendAsync("Page.captureScreenshot", png ? new { format = "png" } : new { format = "jpeg", quality } as object, ct);
        return Convert.FromBase64String(result.GetProperty("data").GetString()!);
    }

    /// <summary>Défilement, en pixels de l'écran (positif : vers le bas de la page), là où est le doigt.</summary>
    public Task ScrollAsync(int dy, int x = Size / 2, int y = Size / 2, int dx = 0, CancellationToken ct = default) =>
        _page.SendAsync("Input.dispatchMouseEvent", new
        {
            type = "mouseWheel", x = x / _zoom, y = y / _zoom, deltaX = dx / _zoom, deltaY = dy / _zoom,
        }, ct);

    /// <summary>Toucher l'écran à cet endroit (coordonnées de l'écran, 0 à 480).</summary>
    public async Task TapAsync(int x, int y, CancellationToken ct = default)
    {
        var point = new { x = x / _zoom, y = y / _zoom };
        await _page.SendAsync("Input.dispatchTouchEvent", new { type = "touchStart", touchPoints = new[] { point } }, ct);
        await _page.SendAsync("Input.dispatchTouchEvent", new { type = "touchEnd", touchPoints = Array.Empty<object>() }, ct);
    }

    /// <summary>Exécute du JavaScript dans la page et rend sa valeur (JSON).</summary>
    public async Task<JsonElement> EvaluateAsync(string expression, CancellationToken ct = default)
    {
        var result = await _page.SendAsync("Runtime.evaluate", new { expression, returnByValue = true, awaitPromise = true }, ct);
        return result.GetProperty("result").TryGetProperty("value", out var value) ? value : default;
    }

    private void OnEvent(string method, JsonElement data)
    {
        switch (method)
        {
            case "Page.screencastFrame":
                var session = data.GetProperty("sessionId").GetInt32();
                _ = AckAsync(session); // sans accusé, le navigateur arrête d'envoyer
                var meta = data.GetProperty("metadata");
                _scrollY = meta.TryGetProperty("scrollOffsetY", out var sy) ? sy.GetDouble() : _scrollY;
                var image = Convert.FromBase64String(data.GetProperty("data").GetString()!);
                var (w, h) = ImageSize(image);
                Frame?.Invoke(new WebFrame(image, w, h, _scrollY, DateTime.UtcNow));
                break;
            case "Network.requestWillBeSent":
                if (data.TryGetProperty("request", out var request) && request.TryGetProperty("url", out var url))
                    Request?.Invoke(url.GetString() ?? "");
                break;
        }
    }

    private async Task AckAsync(int session)
    {
        try
        {
            await _page.SendAsync("Page.screencastFrameAck", new { sessionId = session });
        }
        catch (Exception e) when (e is CdpException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
        {
            // onglet fermé entre-temps
        }
    }

    /// <summary>Largeur et hauteur lues dans l'en-tête du PNG ou du JPEG.</summary>
    public static (int Width, int Height) ImageSize(byte[] image)
    {
        if (image.Length > 24 && image[0] == 0x89 && image[1] == (byte)'P')
            return (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(16)),
                    System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(20)));
        int i = 2;
        while (i + 9 < image.Length)
        {
            if (image[i] != 0xFF) return (0, 0);
            var marker = image[i + 1];
            var length = (image[i + 2] << 8) | image[i + 3];
            if (marker is >= 0xC0 and <= 0xC3) return ((image[i + 7] << 8) | image[i + 8], (image[i + 5] << 8) | image[i + 6]);
            i += 2 + length;
        }
        return (0, 0);
    }

    /// <summary>Coupe la liaison sans fermer l'onglet (le navigateur se ferme juste après).</summary>
    internal async Task DetachAsync() => await _page.DisposeAsync();

    public async ValueTask DisposeAsync()
    {
        await _page.DisposeAsync();
        await _browser.CloseTabAsync(this);
    }
}
