using System.Runtime.Versioning;
using EspDeck.Core.Platform;

namespace EspDeck.Core.Tests;

[SupportedOSPlatform("windows")]
public sealed class WindowsAppCatalogTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("espdeck-apps-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string FakeExe(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void Resolve_StoreApp_KeepsShellPath()
    {
        Assert.Equal(("shell:AppsFolder\\X!App", null), WindowsAppCatalog.Resolve("shell:AppsFolder\\X!App", null, null));
    }

    [Fact]
    public void Resolve_Shortcut_UsesExecutable()
    {
        var exe = FakeExe("Outil.exe");
        Assert.Equal((exe, "--rapide"), WindowsAppCatalog.Resolve("shell:AppsFolder\\outil", exe, "--rapide"));
        Assert.Equal((exe, null), WindowsAppCatalog.Resolve("shell:AppsFolder\\outil", exe, ""));
    }

    [Fact]
    public void Resolve_UpdateLauncher_FindsRealProgram()
    {
        var update = FakeExe("Update.exe");
        Assert.Equal((update, "--processStart Discord.exe"),
            WindowsAppCatalog.Resolve("shell:AppsFolder\\d", update, "--processStart Discord.exe"));

        var real = FakeExe("Discord.exe");
        Assert.Equal((real, null), WindowsAppCatalog.Resolve("shell:AppsFolder\\d", update, "--processStart Discord.exe"));
    }

    [Theory]
    [InlineData("Désinstaller Truc", "x", null, true)]
    [InlineData("Uninstall RetroArch", "x", null, true)]
    [InlineData("Site web", "https://exemple.fr", null, true)]
    [InlineData("Manuel", "x", @"C:\doc\index.html", true)]
    [InlineData("Spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", null, false)]
    public void IsNoise_HidesWhatIsNotAProgram(string name, string id, string? target, bool expected)
    {
        Assert.Equal(expected, WindowsAppCatalog.IsNoise(name, id, target));
    }

    [Fact]
    public async Task List_ReturnsInstalledApps_WithIcons()
    {
        var catalog = new WindowsAppCatalog();
        var apps = await catalog.ListAsync();
        Assert.NotEmpty(apps);

        int icons = 0;
        await catalog.LoadIconsAsync(apps.Take(10), 48, (_, bitmap) =>
        {
            if (bitmap is null) return;
            icons++;
            bitmap.Dispose();
        }, CancellationToken.None);
        Assert.True(icons > 0);
    }
}
