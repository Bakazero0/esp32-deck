using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Tests;

public sealed class AudioMixerTests
{
    [Fact]
    public void WindowsMixer_ListsApps_WithoutChangingThem()
    {
        if (PlatformServices.CreateAudioMixer() is not { } mixer) return;
        var apps = mixer.Apps();
        foreach (var app in apps)
        {
            Assert.InRange(app.Volume, 0, 100);
            Assert.False(string.IsNullOrWhiteSpace(app.Name));
            Console.WriteLine($"{app.Name} ({app.Title}) : {app.Volume} %{(app.Muted ? ", coupé" : "")}");
        }
        Assert.Equal(apps.Count, apps.Select(a => a.Name.ToLowerInvariant()).Distinct().Count());
        Assert.Null(mixer.Change(new AppVolumeAction(VolumeCommand.Up, "programme-qui-n-existe-pas")));
    }

    [Theory]
    [InlineData(VolumeCommand.Up, 95, 100)]
    [InlineData(VolumeCommand.Up, 40, 50)]
    [InlineData(VolumeCommand.Down, 5, 0)]
    [InlineData(VolumeCommand.Mute, 40, 40)]
    public void Apply_StaysBetweenZeroAndHundred(VolumeCommand command, int before, int after) =>
        Assert.Equal(after, AudioLevels.Apply(new AppVolumeAction(command, "x"), before));

    private sealed class FakeMixer : IAudioMixer
    {
        public AudioApp Discord = new("Discord", "Discord", 40, false);

        public IReadOnlyList<AudioApp> Apps() => [Discord];

        public AudioApp? Change(AppVolumeAction action)
        {
            if (!action.App.Equals("discord", StringComparison.OrdinalIgnoreCase)) return null;
            Discord = action.Command == VolumeCommand.Mute ? Discord with { Muted = !Discord.Muted }
                : Discord with { Volume = AudioLevels.Apply(action, Discord.Volume) };
            return Discord;
        }
    }

    [Fact]
    public async Task Runner_ChangesTheApp_AndTheButtonShowsTheLevel()
    {
        var levels = new AudioLevels(new FakeMixer());
        levels.Apps();
        var runner = new EspDeck.Core.Actions.ActionRunner(new NoInput(), new NoWindows(), mixer: levels);
        await runner.RunAsync(new AppVolumeAction(VolumeCommand.Up, "discord", 20));
        Assert.Equal(60, levels.Levels["Discord"].Volume);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(new AppVolumeAction(VolumeCommand.Up, "Spotify")));

        var profile = new Profile
        {
            Pages = [new PageDef
            {
                Id = "p",
                Buttons = [new ButtonDef { Id = "up", Label = "Discord", Icon = "builtin:volume-up", Action = new AppVolumeAction(VolumeCommand.Up, "Discord") },
                           new ButtonDef { Id = "long", Label = "Navigateur web", Action = new AppVolumeAction(VolumeCommand.Down, "discord") }],
            }],
        };
        var looks = EspDeck.Core.Sync.ButtonLooks.Compute(profile, new EspDeck.Core.Obs.ObsState(), DateTime.UtcNow, volumes: levels.Levels);
        Assert.Equal(new EspDeck.Core.Sync.ButtonLook("normal", "Discord 60%"), looks["up"]);
        Assert.Equal(new EspDeck.Core.Sync.ButtonLook("normal", "60 %"), looks["long"]);

        await runner.RunAsync(new AppVolumeAction(VolumeCommand.Mute, "Discord"));
        looks = EspDeck.Core.Sync.ButtonLooks.Compute(profile, new EspDeck.Core.Obs.ObsState(), DateTime.UtcNow, volumes: levels.Levels);
        Assert.Equal(new EspDeck.Core.Sync.ButtonLook("alert", "Discord muet", MutedIcon: true), looks["up"]);
        Assert.Equal("builtin:volume-mute", EspDeck.Core.Sync.ButtonLooks.MutedIcon(profile.Pages[0].Buttons[0]));
    }

    [Fact]
    public void AppVolumeAction_SurvivesTheProfileFile()
    {
        var action = new AppVolumeAction(VolumeCommand.Down, "Spotify", 5);
        var profile = new Profile { Pages = [new PageDef { Id = "p", Buttons = [new ButtonDef { Id = "b", Action = action }] }] };
        Assert.Equal(action, ProfileStore.Deserialize(ProfileStore.Serialize(profile)).Pages[0].Buttons[0].Action);
    }

    private sealed class NoInput : EspDeck.Core.Actions.IInputSimulator
    {
        public void SendHotkey(EspDeck.Core.Actions.Hotkey hotkey) { }
        public void SendMedia(MediaCommand command) { }
    }

    private sealed class NoWindows : EspDeck.Core.Actions.IWindowActivator
    {
        public bool TryActivate(string program) => false;
    }
}
