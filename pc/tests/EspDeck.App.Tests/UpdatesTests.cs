using System.Net;
using System.Text;
using EspDeck.Core.Protocol;
using EspDeck.Core.Updates;

namespace EspDeck.App.Tests;

public class UpdatesTests
{
    private static readonly byte[] Image = [0xE9, 1, 2, 3];
    private static readonly DeckInfo Device = new(1, "0.3.2", "4848S040", [480, 480], "app0", 1000, null);

    private sealed class FakeApp(string? version) : IAppUpdater
    {
        public bool Downloaded, Applied;
        public Task<string?> CheckAsync() => Task.FromResult(version);
        public Task DownloadAsync(Action<int> progress)
        {
            Downloaded = true;
            return Task.CompletedTask;
        }
        public void ApplyAfterExit() => Applied = true;
    }

    private sealed class FakeServer(string? manifest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(manifest is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(request.RequestUri!.AbsolutePath.EndsWith(".json") ? Encoding.UTF8.GetBytes(manifest) : Image),
                });
    }

    private readonly List<string> _log = [];
    private string? _sent;
    private Exception? _sendError;

    private UpdatesViewModel Create(IAppUpdater? app = null, string? firmware = "0.4.0", int proto = 1, string board = "4848S040")
    {
        var manifest = firmware is null ? null
            : $$"""{"version":"{{firmware}}","board":"{{board}}","proto":{{proto}},"file":"fw.bin","size":4,"sha256":"{{DeckClient.Sha256Hex(Image)}}"}""";
        return new UpdatesViewModel(app, new FirmwareFeed(new HttpClient(new FakeServer(manifest)), new Uri("http://test/")),
            (image, version, _) =>
            {
                Assert.Equal(Image, image);
                _sent = version;
                return _sendError is null ? Task.CompletedTask : Task.FromException(_sendError);
            }, _log.Add);
    }

    [Fact]
    public async Task OffersAppFirst_ThenFirmware()
    {
        var vm = Create(new FakeApp("0.5.0"));
        vm.ShowDevice(Device);
        await vm.CheckAsync(manual: false);
        Assert.True(vm.IsVisible);
        Assert.Contains("0.5.0", vm.Text);

        vm.DismissCommand.Execute(null);
        Assert.Contains("Firmware 0.4.0", vm.Text);
        vm.DismissCommand.Execute(null);
        Assert.False(vm.IsVisible);

        await vm.CheckAsync(manual: false); // « Plus tard » vaut jusqu'au prochain lancement
        Assert.False(vm.IsVisible);
        await vm.CheckAsync(manual: true);
        Assert.Contains("0.5.0", vm.Text);
    }

    [Fact]
    public async Task AppUpdate_IsAppliedOnlyWhenTheUserAgreesToQuit()
    {
        var app = new FakeApp("0.5.0");
        var vm = Create(app);
        await vm.CheckAsync(manual: false);

        vm.QuitAndRun = _ => Task.CompletedTask; // « Annuler »
        await vm.ActCommand.ExecuteAsync(null);
        Assert.True(app.Downloaded);
        Assert.False(app.Applied);
        Assert.True(vm.CanAct);

        vm.QuitAndRun = beforeExit =>
        {
            beforeExit();
            return Task.CompletedTask;
        };
        await vm.ActCommand.ExecuteAsync(null);
        Assert.True(app.Applied);
    }

    [Fact]
    public async Task FirmwareIsOfferedWhenDeviceConnects_ThenSent()
    {
        var vm = Create();
        await vm.CheckAsync(manual: false);
        Assert.False(vm.IsVisible);

        vm.ShowDevice(Device);
        Assert.Contains("0.3.2", vm.Text);
        await vm.ActCommand.ExecuteAsync(null);
        Assert.Equal("0.4.0", _sent);
        vm.ShowDevice(Device with { Fw = "0.4.0" });
        Assert.Contains("à jour", vm.Text);
        Assert.False(vm.CanAct);
    }

    [Fact]
    public async Task FirmwareFailure_StaysVisibleAfterReconnection()
    {
        _sendError = new DeckException("revenu à la 0.3.2");
        var vm = Create();
        vm.ShowDevice(Device);
        await vm.CheckAsync(manual: false);
        await vm.ActCommand.ExecuteAsync(null);
        vm.ShowDevice(Device with { Partition = "app1" });
        Assert.Contains("revenu à la 0.3.2", vm.Text);
        Assert.Equal("Réessayer", vm.ActionText);

        _sendError = null;
        await vm.ActCommand.ExecuteAsync(null);
        Assert.Contains("à jour", vm.Text);
    }

    [Theory]
    [InlineData("0.3.2", 1, "4848S040")]
    [InlineData("0.4.0", 2, "4848S040")]
    [InlineData("0.4.0", 1, "autre")]
    [InlineData(null, 1, "")]
    public async Task FirmwareIsNotOfferedWhenUnsuitable(string? version, int proto, string board)
    {
        var vm = Create(firmware: version, proto: proto, board: board);
        vm.ShowDevice(Device);
        await vm.CheckAsync(manual: false);
        Assert.False(vm.IsVisible);
        await vm.CheckAsync(manual: true); // une recherche demandée donne toujours une réponse
        Assert.True(vm.IsVisible);
        Assert.False(vm.CanAct);
    }
}
