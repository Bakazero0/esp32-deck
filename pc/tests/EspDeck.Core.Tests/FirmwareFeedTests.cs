using System.Net;
using System.Text;
using EspDeck.Core.Platform;
using EspDeck.Core.Protocol;
using EspDeck.Core.Updates;

namespace EspDeck.Core.Tests;

public class FirmwareFeedTests
{
    private static readonly byte[] Image = [0xE9, 1, 2, 3, 4, 5];

    private sealed class FakeServer(Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(files.TryGetValue(request.RequestUri!.AbsolutePath, out var data)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static FirmwareFeed Feed(string manifest, byte[]? image = null) => new(
        new HttpClient(new FakeServer(new()
        {
            ["/dl/firmware.json"] = Encoding.UTF8.GetBytes(manifest),
            ["/dl/fw.bin"] = image ?? Image,
        })), new Uri("http://test/dl/"));

    private static string Manifest(string file = "fw.bin", int size = 6) =>
        $$"""{"version":"0.4.0","board":"4848S040","proto":1,"file":"{{file}}","size":{{size}},"sha256":"{{DeckClient.Sha256Hex(Image)}}"}""";

    [Fact]
    public async Task DownloadsTheDescribedFirmware()
    {
        var feed = Feed(Manifest());
        var release = await feed.GetLatestAsync();
        Assert.Equal("0.4.0", release.Version);
        Assert.Equal(Image, await feed.DownloadAsync(release));
    }

    [Fact]
    public async Task RejectsAlteredFirmware()
    {
        var feed = Feed(Manifest(), [0xE9, 1, 2, 3, 4, 6]);
        var release = await feed.GetLatestAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => feed.DownloadAsync(release));
    }

    [Theory]
    [InlineData("../fw.bin", 6)]
    [InlineData("fw.bin", 0)]
    [InlineData("fw.bin", 50_000_000)]
    public async Task RejectsSuspiciousManifest(string file, int size) =>
        await Assert.ThrowsAsync<InvalidDataException>(() => Feed(Manifest(file, size)).GetLatestAsync());

    [Fact]
    public async Task RejectsIncompleteManifest() =>
        await Assert.ThrowsAsync<InvalidDataException>(() => Feed("""{"version":"0.4.0"}""").GetLatestAsync());

    [Theory]
    [InlineData("0.4.0", "0.3.2", true)]
    [InlineData("0.10.0", "0.9.0", true)]
    [InlineData("0.4.0", "0.4.0", false)]
    [InlineData("0.3.2", "0.4.0", false)]
    [InlineData("0.4.0", "0.4.0-test", true)]
    [InlineData("0.4.0-test", "0.4.0", false)]
    [InlineData("n'importe quoi", "0.4.0", false)]
    public void ComparesVersions(string candidate, string installed, bool newer) =>
        Assert.Equal(newer, FirmwareFeed.IsNewer(candidate, installed));

    [Fact]
    public void AutoStart_WritesAndRemovesItsOwnEntry()
    {
        if (!OperatingSystem.IsWindows()) return;
        var name = "EspDeck-test-" + Guid.NewGuid().ToString("N");
        var autoStart = new WindowsAutoStart("\"C:\\inexistant.exe\" --minimized", name);
        Assert.False(autoStart.IsEnabled);
        try
        {
            autoStart.Set(true);
            Assert.True(autoStart.IsEnabled);
            // Entrée laissée par une autre copie de l'application
            Assert.False(new WindowsAutoStart("autre.exe", name).IsEnabled);
        }
        finally
        {
            autoStart.Set(false);
        }
        Assert.False(autoStart.IsEnabled);
        autoStart.Set(false);
    }
}
