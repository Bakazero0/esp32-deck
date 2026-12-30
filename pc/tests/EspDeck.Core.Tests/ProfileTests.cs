using System.Text.Json;
using EspDeck.Core.Actions;
using EspDeck.Core.Icons;
using EspDeck.Core.Profiles;
using EspDeck.Core.Sync;
using SkiaSharp;

namespace EspDeck.Core.Tests;

public class ProfileTests
{
    [Theory]
    [InlineData("Ctrl+Shift+F1", KeyModifiers.Ctrl | KeyModifiers.Shift, "F1")]
    [InlineData("win+d", KeyModifiers.Meta, "D")]
    [InlineData("Alt + Tab", KeyModifiers.Alt, "Tab")]
    [InlineData("Space", KeyModifiers.None, "Space")]
    public void Hotkey_Parses(string text, KeyModifiers modifiers, string key)
    {
        Assert.Equal(new Hotkey(modifiers, key), Hotkey.Parse(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Hyper+A")]
    [InlineData("Ctrl+F25")]
    public void Hotkey_RejectsInvalid(string text)
    {
        Assert.Throws<FormatException>(() => Hotkey.Parse(text));
    }

    [Fact]
    public void Dki_HasHeaderAndThreeBytesPerPixel()
    {
        var data = IconRenderer.RenderDki("builtin:mic", 64);

        Assert.Equal("DKI1"u8.ToArray(), data[..4]);
        Assert.Equal(64, BitConverter.ToUInt16(data, 4));
        Assert.Equal(64, BitConverter.ToUInt16(data, 6));
        Assert.Equal(1, data[8]);
        Assert.Equal(12 + 64 * 64 * 3, data.Length);
    }

    [Fact]
    public void Bundle_IsDeterministic()
    {
        var first = DeviceBundle.Build(DefaultProfile.Create());
        var second = DeviceBundle.Build(DefaultProfile.Create());

        Assert.Empty(first.Warnings);
        Assert.Equal(first.ConfigSha256, second.ConfigSha256);
        Assert.Equal(first.Files.Keys.Order(), second.Files.Keys.Order());
    }

    [Fact]
    public void Bundle_ConfigKeepsNavigationButNotActions()
    {
        var bundle = DeviceBundle.Build(DefaultProfile.Create());
        using var config = JsonDocument.Parse(bundle.Config);

        var stream = config.RootElement.GetProperty("pages")[0];
        var apps = stream.GetProperty("buttons").EnumerateArray().Single(b => b.GetProperty("id").GetString() == "apps");

        Assert.Equal("apps", apps.GetProperty("nav").GetString());
        Assert.DoesNotContain("hotkey", System.Text.Encoding.UTF8.GetString(bundle.Config));
        Assert.All(stream.GetProperty("buttons").EnumerateArray(),
            b => Assert.True(bundle.Files.ContainsKey(b.GetProperty("icon").GetString()!)));
    }

    [Fact]
    public void Bundle_WebPageIsFlaggedAndCarriesNoButtons()
    {
        var profile = DefaultProfile.Create();
        var page = profile.AddPage("Guide");
        page.Web = new WebPageSettings { Url = "maxroll.gg/wow-forever", Zoom = 1.25 };
        page.Buttons.Add(new ButtonDef { Pos = 0, Id = "reste", Label = "Reste" });

        using var config = JsonDocument.Parse(DeviceBundle.Build(profile).Config);
        var pages = config.RootElement.GetProperty("pages").EnumerateArray().ToList();
        var web = pages.Single(p => p.GetProperty("name").GetString() == "Guide");

        Assert.True(web.GetProperty("web").GetBoolean());
        Assert.Empty(web.GetProperty("buttons").EnumerateArray());
        Assert.DoesNotContain("maxroll", System.Text.Encoding.UTF8.GetString(DeviceBundle.Build(profile).Config)); // l'adresse reste sur le PC
        Assert.All(pages.Where(p => p.GetProperty("name").GetString() != "Guide"), p => Assert.False(p.TryGetProperty("web", out _)));

        var loaded = ProfileStore.Deserialize(ProfileStore.Serialize(profile)).Pages.Single(p => p.Name == "Guide");
        Assert.True(loaded.IsWeb);
        Assert.False(loaded.HasButtons);
        Assert.Equal("maxroll.gg/wow-forever", loaded.Web!.Url);
        Assert.Equal(1.25, loaded.Web.Zoom);
    }

    [Theory]
    [InlineData("maxroll.gg/wow-forever", "https://maxroll.gg/wow-forever")]
    [InlineData(" http://192.168.1.20:8080/aide ", "http://192.168.1.20:8080/aide")]
    [InlineData("", null)]
    [InlineData("ftp://exemple.fr", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("https://", null)]
    public void WebUrl_IsCompletedOrRefused(string url, string? expected)
    {
        Assert.Equal(expected, WebPageSettings.Normalize(url));
    }

    [Fact]
    public void ProfileStore_RoundTripsActions()
    {
        var folder = Path.Combine(Path.GetTempPath(), "espdeck-tests-" + Guid.NewGuid());
        try
        {
            var store = new ProfileStore(folder);
            var created = store.Load(); // crée le profil par défaut
            var loaded = store.Load();

            var mic = loaded.FindButton("stream", "mic");
            Assert.Equal(new HotkeyAction("Ctrl+Shift+M"), mic?.Action);
            Assert.Equal(new MediaAction(MediaCommand.PlayPause), loaded.FindButton("stream", "music")?.Action);
            Assert.Equal(created.Pages.Count, loaded.Pages.Count);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("google.com", "https://google.com")]
    [InlineData(" https://google.com ", "https://google.com")]
    [InlineData("ms-settings:", "ms-settings:")]
    [InlineData("mailto:a@b.fr", "mailto:a@b.fr")]
    [InlineData("localhost:8080", "https://localhost:8080")]
    public void Url_GetsMissingScheme(string url, string expected)
    {
        Assert.Equal(expected, ActionRunner.CompleteUrl(url));
    }

    [Fact]
    public void Normalize_RepairsHandEditedProfile()
    {
        var profile = ProfileStore.Deserialize("""
            {"grid":"5x5","brightness":400,"startPage":"absente","pages":[
              {"id":"a","name":"A","parent":"b","buttons":[{"pos":1,"id":"x","nav":"absente"}]},
              {"id":"b","name":"B","parent":"a"}]}
            """);

        Assert.Equal(("4x3", 100, "a"), (profile.Grid, profile.Brightness, profile.StartPage));
        Assert.Equal("", profile.Pages[0].Buttons[0].Nav);
        Assert.Equal(2, profile.PageTree().Count());
    }

    [Fact]
    public void Profile_RoundTripsThroughJson()
    {
        var json = ProfileStore.Serialize(DefaultProfile.Create());
        Assert.Equal(json, ProfileStore.Serialize(ProfileStore.Deserialize(json)));
    }

    [Fact]
    public void CropPlate_EnlargesLogo_AndLeavesOtherIconsAlone()
    {
        using var store = new SKBitmap(256, 256, SKColorType.Bgra8888, SKAlphaType.Premul);
        store.Erase(SKColors.Green);
        store.Erase(SKColors.White, new SKRectI(96, 96, 160, 160));

        using var cropped = IconRenderer.CropPlate(store)!;
        Assert.Equal(0, cropped.GetPixel(0, 0).Alpha);                // coin arrondi
        Assert.Equal(SKColors.Green, cropped.GetPixel(128, 20));      // marge
        Assert.Equal(SKColors.White, cropped.GetPixel(60, 128));      // logo agrandi

        using var transparent = new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul);
        transparent.Erase(SKColors.Transparent);
        Assert.Null(IconRenderer.CropPlate(transparent));
    }
}
