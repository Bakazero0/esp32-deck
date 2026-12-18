using System.IO.Compression;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Tests;

public sealed class ProfilePackageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "espdeck-tests-" + Guid.NewGuid());

    public ProfilePackageTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Sub(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    [Fact]
    public void ExportThenImport_CarriesImagesToTheOtherComputer()
    {
        var mine = new ProfileStore(Sub("moi"));
        var image = Path.Combine(Sub("images"), "logo.png");
        File.WriteAllBytes(image, [1, 2, 3]);
        var profile = DefaultProfile.Create();
        var buttons = profile.Pages[0].Buttons;
        buttons[0].Icon = image;
        buttons[1].Icon = image; // la même image ne part qu'une fois
        buttons[2].Icon = Path.Combine(_root, "disparue.png");
        buttons[3].Action = new LaunchAction(@"C:\Introuvable\jeu.exe");
        var builtin = buttons[4].Icon;
        var package = Path.Combine(_root, "profil" + ProfilePackage.Extension);

        Assert.Equal(1, ProfilePackage.Export(profile, package));
        using (var zip = ZipFile.OpenRead(package))
            Assert.Equal(["icons/logo.png", "profile.json"], zip.Entries.Select(e => e.FullName).Order());

        var friend = new ProfileStore(Sub("ami"));
        var report = ProfilePackage.Import(package, friend);
        var imported = report.Profile.Pages[0].Buttons;

        Assert.Equal(Path.Combine(friend.Folder, "icons", "logo.png"), imported[0].Icon);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(imported[0].Icon!));
        Assert.Equal(imported[0].Icon, imported[1].Icon);
        Assert.Null(imported[2].Icon);
        Assert.Equal(builtin, imported[4].Icon);
        Assert.Equal([imported[3].Label], report.MissingPrograms);
        Assert.Equal(profile.Pages.Count, report.Profile.Pages.Count);
    }

    [Fact]
    public void Import_KeepsAnotherImageWithTheSameName()
    {
        var store = new ProfileStore(Sub("ami"));
        var existing = Path.Combine(Directory.CreateDirectory(Path.Combine(store.Folder, "icons")).FullName, "logo.png");
        File.WriteAllBytes(existing, [9]);
        var image = Path.Combine(Sub("images"), "logo.png");
        File.WriteAllBytes(image, [1, 2, 3]);
        var profile = DefaultProfile.Create();
        profile.Pages[0].Buttons[0].Icon = image;
        var package = Path.Combine(_root, "p.espdeck");
        ProfilePackage.Export(profile, package);

        var icon = ProfilePackage.Import(package, store).Profile.Pages[0].Buttons[0].Icon!;

        Assert.Equal([9], File.ReadAllBytes(existing));
        Assert.Equal("logo-2.png", Path.GetFileName(icon));
    }

    [Fact]
    public void Import_NeverWritesOutsideTheIconFolder()
    {
        var profile = DefaultProfile.Create();
        profile.Pages[0].Buttons[0].Icon = "icons/../../evil.png";
        var package = Path.Combine(_root, "piege.espdeck");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("profile.json").Open())) w.Write(ProfileStore.Serialize(profile));
            using (var s = zip.CreateEntry("icons/evil.png").Open()) s.Write([1]);
        }
        var store = new ProfileStore(Sub("ami"));

        var icon = ProfilePackage.Import(package, store).Profile.Pages[0].Buttons[0].Icon!;

        Assert.Equal(Path.Combine(store.Folder, "icons", "evil.png"), icon);
        Assert.False(File.Exists(Path.Combine(_root, "evil.png")));
    }

    [Fact]
    public void Import_RefusesWhatIsNotAProfile()
    {
        var text = Path.Combine(_root, "texte.espdeck");
        File.WriteAllText(text, "bonjour");
        var empty = Path.Combine(_root, "vide.espdeck");
        using (ZipFile.Open(empty, ZipArchiveMode.Create)) { }
        var store = new ProfileStore(Sub("ami"));

        Assert.Equal("ce fichier n'est pas un profil ESP32 Deck lisible",
            Assert.Throws<InvalidDataException>(() => ProfilePackage.Import(text, store)).Message);
        Assert.Equal("ce fichier ne contient pas de profil ESP32 Deck",
            Assert.Throws<InvalidDataException>(() => ProfilePackage.Import(empty, store)).Message);
    }
}
