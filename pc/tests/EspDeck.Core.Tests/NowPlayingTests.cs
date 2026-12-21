using EspDeck.Core.Obs;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;
using EspDeck.Core.Sync;

namespace EspDeck.Core.Tests;

public class NowPlayingTests
{
    private static Profile WithPlayPause() => new()
    {
        Pages =
        [
            new PageDef
            {
                Id = "p", Name = "Musique",
                Buttons =
                [
                    new ButtonDef { Id = "play", Label = "Lecture", Action = new MediaAction(MediaCommand.PlayPause) },
                    new ButtonDef { Id = "next", Label = "Suivant", Action = new MediaAction(MediaCommand.Next) },
                ],
            },
        ],
    };

    private static Dictionary<string, ButtonLook> Looks(NowPlaying? playing) =>
        ButtonLooks.Compute(WithPlayPause(), new ObsState(), DateTime.UtcNow, playing: playing);

    [Fact]
    public void PlayPauseShowsTheTitle_BlueWhilePlaying()
    {
        var looks = Looks(new NowPlaying("Bohemian Rhapsody", "Queen", "Spotify.exe", Playing: true));
        Assert.Equal(new ButtonLook("accent", "Bohemian Rh…"), looks["play"]);
        Assert.False(looks.ContainsKey("next"));

        Assert.Equal(new ButtonLook("normal", "Hello"), Looks(new NowPlaying("Hello", "Adele", "", Playing: false))["play"]);
        Assert.Empty(Looks(null));
    }

    [Fact]
    public void UnreadableTitle_FallsBackToTheArtist()
    {
        Assert.Equal("Yoasobi", Looks(new NowPlaying("夜に駆ける", "Yoasobi", "", true))["play"].Label);
        Assert.Null(Looks(new NowPlaying("夜に駆ける", "YOASOBI ヨアソビ".Replace("YOASOBI ", ""), "", true))["play"].Label);
    }

    [Theory]
    [InlineData("Café crème", "Café crème")]
    [InlineData("Łódź – Œuvre…", "Lódz – OEuvre…")]
    [InlineData("Song 🎵  name", "Song name")]
    [InlineData("‘Quoted’", "’Quoted’")]
    [InlineData("Ğüzel Şarkı", "Guzel Sarkı")]
    public void DeviceText_KeepsWhatTheFontsCanShow(string text, string expected)
    {
        var clean = DeviceText.Clean(text);
        Assert.All(clean, c => Assert.True(DeviceText.IsSupported(c), $"« {c} » non affichable"));
        if (expected.All(DeviceText.IsSupported)) Assert.Equal(expected, clean);
    }

    [Fact]
    public async Task WindowsMedia_IsReadable()
    {
        if (PlatformServices.CreateMediaInfo() is not { } media) return;
        var playing = await media.ReadAsync(); // rien en lecture : null
        if (playing is not null) Assert.False(string.IsNullOrWhiteSpace(playing.Title));
    }
}
