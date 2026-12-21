using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Tests;

public class AutoPagesTests
{
    private static Profile MakeProfile() => new()
    {
        StartPage = "home",
        Pages =
        [
            new PageDef { Id = "home", Name = "Accueil" },
            new PageDef { Id = "obs", Name = "OBS", Apps = ["obs64"] },
            new PageDef { Id = "game", Name = "Jeu", Apps = ["eldenring", "Cyberpunk2077"] },
        ],
    };

    private sealed class Harness
    {
        public DateTime Now = new(2026, 12, 21, 20, 0, 0, DateTimeKind.Utc);
        public readonly AutoPages Auto;
        public readonly Profile Profile = MakeProfile();

        public Harness()
        {
            Auto = new AutoPages(null, () => Now);
            Auto.Reset("home");
        }

        /// <summary>Le programme passe au premier plan et y reste.</summary>
        public string? Focus(string? app)
        {
            Assert.Null(Auto.Decide(Profile, app)); // pas tout de suite
            Now += AutoPages.Settle;
            return Auto.Decide(Profile, app);
        }
    }

    [Fact]
    public void OpensThePageOfTheApp_AndGoesBackWhenLeavingIt()
    {
        var h = new Harness();
        Assert.Null(h.Focus("chrome"));
        Assert.Equal("obs", h.Focus("obs64"));
        Assert.Null(h.Auto.Decide(h.Profile, "obs64")); // déjà affichée
        Assert.Equal("game", h.Focus("ELDENRING")); // sans tenir compte des majuscules
        Assert.Equal("home", h.Focus("Discord"));    // page d'avant, pas celle d'OBS
        Assert.Null(h.Focus("chrome"));
    }

    [Fact]
    public void GoesBackToThePageShownBefore()
    {
        var h = new Harness();
        h.Auto.DevicePage("other");
        h.Profile.Pages.Add(new PageDef { Id = "other", Name = "Autre" });
        Assert.Equal("obs", h.Focus("obs64"));
        Assert.Equal("other", h.Focus("explorer"));
    }

    [Fact]
    public void QuickWindowSwitchesAndOwnWindowsChangeNothing()
    {
        var h = new Harness();
        Assert.Null(h.Auto.Decide(h.Profile, "obs64"));
        h.Now += TimeSpan.FromMilliseconds(200);
        Assert.Null(h.Auto.Decide(h.Profile, "chrome")); // passage rapide : OBS n'a pas compté
        Assert.Null(h.Focus("EspDeck"));
        Assert.Null(h.Focus(null));
        Assert.Equal("obs", h.Focus("obs64"));
        Assert.Null(h.Focus("EspDeck")); // on règle le deck : la page d'OBS reste
        Assert.Equal("home", h.Focus("chrome"));
    }

    [Fact]
    public void ChangingPageByHandCancelsTheReturn()
    {
        var h = new Harness();
        Assert.Equal("obs", h.Focus("obs64"));
        h.Auto.DevicePage("game");
        Assert.Null(h.Focus("chrome")); // on reste où l'on est allé
    }

    [Fact]
    public void AfterANewConfigurationTheAppIsTakenIntoAccountAgain()
    {
        var h = new Harness();
        Assert.Equal("obs", h.Focus("obs64"));
        h.Auto.Reset("home"); // RELOAD : retour à la page de départ
        Assert.Equal("obs", h.Auto.Decide(h.Profile, "obs64"));
    }

    [Fact]
    public void AppLinkedWhileItWasAlreadyFocused_OpensItsPage()
    {
        // OBS ouvert avant de lier la page, puis réglage dans ESP32 Deck, puis retour sur OBS
        var h = new Harness();
        h.Profile.Pages[1].Apps = null;
        Assert.Null(h.Focus("obs64"));
        Assert.Null(h.Focus("EspDeck"));
        h.Profile.Pages[1].Apps = ["obs64"];
        // Le passage par ESP32 Deck ne compte pas : le retour sur OBS agit tout de suite
        Assert.Equal("obs", h.Auto.Decide(h.Profile, "obs64"));
    }

    [Fact]
    public void Normalize_KeepsEachAppOnASinglePage()
    {
        var profile = MakeProfile();
        profile.Pages[0].Apps = [" OBS64 ", "", "notepad", "notepad"];
        profile.Normalize();
        Assert.Equal(["OBS64", "notepad"], profile.Pages[0].Apps);
        Assert.Null(profile.Pages[1].Apps); // obs64 reste à la première page qui le cite
        Assert.True(profile.Pages[2].OpensWith("cyberpunk2077"));
    }

    [Fact]
    public void Apps_AreSavedInTheProfile()
    {
        var json = ProfileStore.Serialize(MakeProfile());
        Assert.Equal(["eldenring", "Cyberpunk2077"], ProfileStore.Deserialize(json).Pages[2].Apps);
    }

    [Fact]
    public void WindowsApps_AreReadable()
    {
        if (!OperatingSystem.IsWindows()) return;
        var apps = new WindowsForegroundApps();
        _ = apps.Foreground();
        var running = apps.Running();
        Assert.DoesNotContain(running, a => a.Name == "EspDeck" || a.Name == "explorer");
        Assert.Equal(running.Count, running.Select(a => a.Name.ToLowerInvariant()).Distinct().Count());
    }
}
