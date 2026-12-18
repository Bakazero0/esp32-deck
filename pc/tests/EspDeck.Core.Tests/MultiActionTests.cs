using System.Diagnostics;
using EspDeck.Core.Actions;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Tests;

public class MultiActionTests
{
    private sealed class Recorder : IInputSimulator, IWindowActivator
    {
        public List<string> Sent { get; } = [];
        public void SendHotkey(Hotkey hotkey) => Sent.Add("hotkey");
        public void SendMedia(MediaCommand command) => Sent.Add(command.ToString());
        public bool TryActivate(string program) => false;
    }

    [Fact]
    public async Task Steps_RunInOrder_WithTheirPauses()
    {
        var system = new Recorder();
        var multi = new MultiAction([new MediaAction(MediaCommand.Mute), new DelayAction(150), new MediaAction(MediaCommand.Next)]);
        var watch = Stopwatch.StartNew();

        await new ActionRunner(system, system).RunAsync(multi);

        Assert.Equal(["Mute", "Next"], system.Sent);
        Assert.True(watch.ElapsedMilliseconds >= 140, $"{watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task FailingStep_StopsTheRest_AndSaysWhichOne()
    {
        var system = new Recorder();
        var multi = new MultiAction([new MediaAction(MediaCommand.Mute), new LaunchAction(@"C:\absent\jeu.exe"), new MediaAction(MediaCommand.Next)]);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new ActionRunner(system, system).RunAsync(multi));

        Assert.StartsWith("étape 2 : ", error.Message);
        Assert.Equal(["Mute"], system.Sent);
    }

    [Fact]
    public void Profile_KeepsMultiActionsAndLongPress()
    {
        var profile = DefaultProfile.Create();
        var button = profile.Pages[0].Buttons[0];
        button.Action = new MultiAction([new HotkeyAction("Ctrl+F1"), new DelayAction(500), new ObsAction(ObsCommand.Scene, "Jeu")]);
        button.LongAction = new MediaAction(MediaCommand.Mute);

        var back = ProfileStore.Deserialize(ProfileStore.Serialize(profile)).Pages[0].Buttons[0];

        Assert.Equal(button.Action, back.Action);
        Assert.Equal(button.LongAction, back.LongAction);
        Assert.NotEqual(button.Action, new MultiAction([new HotkeyAction("Ctrl+F1")]));
    }

    [Fact]
    public void LongPress_UsesItsOwnAction_OrFallsBackToTheNormalOne()
    {
        var button = new ButtonDef { Action = new MediaAction(MediaCommand.PlayPause) };
        Assert.Equal((button.Action, false), DeckService.ActionFor(button, "long"));
        Assert.Equal((button.Action, false), DeckService.ActionFor(button, "click"));

        button.LongAction = new MediaAction(MediaCommand.Next);
        Assert.Equal((button.LongAction, true), DeckService.ActionFor(button, "long"));
        Assert.Equal((button.Action, false), DeckService.ActionFor(button, "click"));
    }
}
