using System.Text;
using EspDeck.Core.Diagnostics;

namespace EspDeck.Core.Tests;

public class DiagnosticsTests
{
    private static (int, int)[] Touched(Func<int, int, (int, int)> map) =>
        TouchCheck.Targets.Select(t => map(t.X, t.Y)).Select(p => (p.Item1 + 7, p.Item2 - 5)).ToArray();

    [Fact]
    public void TouchCheck_FindsTheDefect()
    {
        Assert.StartsWith("tactile correct", TouchCheck.Analyze(Touched((x, y) => (x, y))));
        Assert.StartsWith("axe horizontal inversé", TouchCheck.Analyze(Touched((x, y) => (480 - x, y))));
        Assert.StartsWith("axe vertical inversé", TouchCheck.Analyze(Touched((x, y) => (x, 480 - y))));
        Assert.StartsWith("axes échangés", TouchCheck.Analyze(Touched((x, y) => (y, x))));
        Assert.StartsWith("test incomplet (2", TouchCheck.Analyze([(40, 40), (440, 40)]));
        Assert.StartsWith("positions incohérentes", TouchCheck.Analyze([(240, 240), (240, 240), (240, 240), (240, 240)]));
    }

    [Fact]
    public void BootLog_KeepsReadableLinesOnly()
    {
        var bytes = new List<byte>();
        bytes.AddRange(Encoding.ASCII.GetBytes("ESP-ROM:esp32s3-20210327\r\nrst:0xc (RTC_SW_CPU_RST),boot:0x8 (SPI_FAST_FLASH_BOOT)\r\n"));
        bytes.AddRange([0x00, 0x05, 0x90, 0x12, 0xff, 0x00, 0x83, 0x01, (byte)'\n']); // trame binaire du deck
        bytes.AddRange(Encoding.ASCII.GetBytes("Guru Meditation Error: Core  1 panic'ed (LoadProhibited)\n"));
        var text = BootLog.Printable(bytes);
        Assert.Equal(["ESP-ROM:esp32s3-20210327", "rst:0xc (RTC_SW_CPU_RST),boot:0x8 (SPI_FAST_FLASH_BOOT)",
                      "Guru Meditation Error: Core  1 panic'ed (LoadProhibited)"], text.Split('\n'));
    }

    [Fact]
    public void DeviceDiag_DescribesTheBoardAndItsProblems()
    {
        const string json = """
            {"fw":"0.6.0","chip":{"model":"ESP32-S3","rev":0,"cores":2,"mhz":240,"sdk":"v5.1"},
             "mem":{"flash":16777216,"psram":0,"psramFree":0,"heapFree":200000,"heapMin":150000,"heapMaxBlock":100000},
             "reset":"brownout","uptime":75,"display":true,"panel":"st7701_type9",
             "touch":{"addr":20,"id":"911","xMax":800,"yMax":480,"touches":3,"errors":0},
             "fs":{"ok":true,"free":9000000},"ota":{"partition":"app0","pending":false},
             "logs":["0s E tactile GT911 introuvable"]}
            """;
        var diag = DeviceDiag.Parse(json);
        Assert.Contains(diag.Lines, l => l.StartsWith("Puce : ESP32-S3 révision 0, 2 cœurs"));
        Assert.Contains(diag.Lines, l => l.Contains("adresse 0x14") && l.Contains("800×480"));
        Assert.Contains(diag.Problems, p => p.StartsWith("PSRAM de 0 Ko"));
        Assert.Contains(diag.Problems, p => p.StartsWith("chute de tension"));
        Assert.DoesNotContain(diag.Problems, p => p.Contains("800×480")); // résolution déclarée : pas fiable
        Assert.DoesNotContain(diag.Problems, p => p.StartsWith("flash"));
        Assert.Equal(["0s E tactile GT911 introuvable"], diag.Logs);

        // Carte qui marche : 7,3 Mo de PSRAM utilisables
        Assert.DoesNotContain(DeviceDiag.Parse(json.Replace("\"psram\":0", "\"psram\":7602176")).Problems, p => p.StartsWith("PSRAM"));
    }

    [Fact]
    public void Report_HidesTheWindowsUser()
    {
        var report = new DiagnosticReport();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        report.Add("Journal", $"Icône lue dans {Path.Combine(home, "Pictures", "logo.png")}");
        var text = report.ToText();
        Assert.Contains("%USERPROFILE%", text);
        if (Environment.UserName.Length >= 3) Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
    }

    private const string Reference = """
        {"fw":"0.6.0","chip":{"model":"ESP32-S3","rev":2},"mem":{"flash":16777216,"psram":7602176},
         "touch":{"addr":93,"id":"911?","xMax":1024,"yMax":600}}
        """;

    [Fact]
    public void BoardSignature_ReadsWhatTheFirmwareMeasures()
    {
        Assert.Equal(new BoardSignature("ESP32-S3", 16, 8, "GT911 911"), BoardSignature.FromDiag(Reference));
        Assert.Equal("aucun", BoardSignature.FromDiag(Reference.Replace("\"addr\":93", "\"addr\":0"))!.Touch);
        Assert.Null(BoardSignature.FromDiag("pas du json"));
    }

    [Fact]
    public void BoardCatalog_ShippedListKnowsTheReferenceBoard()
    {
        var boards = BoardCatalog.Embedded();
        var verdict = BoardCatalog.Judge(boards, BoardSignature.FromDiag(Reference)!, testsPassed: true);
        Assert.StartsWith("Carte reconnue : Guition ESP32-4848S040 (compatible)", verdict.Summary);
        Assert.False(verdict.NeedsDeclaration);
    }

    [Fact]
    public void BoardCatalog_AsksToDeclareAnUnknownOrFailingBoard()
    {
        var boards = BoardCatalog.Embedded();
        var other = BoardCatalog.Judge(boards, new BoardSignature("ESP32-S3", 8, 8, "GT911 911"), testsPassed: true);
        Assert.True(other.NeedsDeclaration);
        Assert.Contains("flash 8 Mo au lieu de 16 Mo", other.Summary);
        Assert.Contains("envoyez ce rapport", other.Summary);

        var failing = BoardCatalog.Judge(boards, BoardSignature.FromDiag(Reference)!, testsPassed: false);
        Assert.True(failing.NeedsDeclaration);
        Assert.Contains("les tests guidés échouent", failing.Summary);

        var pending = BoardCatalog.Judge(
            [new KnownBoard("x", "Carte X", "a-tester", "2026-12-22", null, new BoardSignature("ESP32-S3", 16, 8, "GT911 911"))],
            BoardSignature.FromDiag(Reference)!, testsPassed: true);
        Assert.True(pending.NeedsDeclaration); // à passer en « validée »
        Assert.Contains("pas encore validée", pending.Summary);
    }

    [Fact]
    public async Task BoardCatalog_FallsBackToTheShippedListOffline()
    {
        using var http = new HttpClient(new FailingHandler());
        var boards = await BoardCatalog.LoadAsync(http);
        Assert.Contains(boards, b => b.Id == "guition-4848s040");
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("hors ligne");
    }
}
