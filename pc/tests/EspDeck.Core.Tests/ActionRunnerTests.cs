using EspDeck.Core.Actions;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Tests;

public class ActionRunnerTests
{
    private sealed class FakeSystem : IInputSimulator, IWindowActivator
    {
        public string? Activated;
        public void SendHotkey(Hotkey hotkey) { }
        public void SendMedia(MediaCommand command) { }

        public bool TryActivate(string program)
        {
            Activated = program;
            return true;
        }
    }

    [Fact]
    public async Task Launch_FocusesRunningProgramInsteadOfStartingIt()
    {
        var system = new FakeSystem();

        // Le chemin n'existe pas : un lancement lèverait une exception
        await new ActionRunner(system, system).RunAsync(new LaunchAction(@"C:\absent\Programme.exe", FocusIfRunning: true));

        Assert.Equal(@"C:\absent\Programme.exe", system.Activated);
    }

    [Fact]
    public async Task Launch_IgnoresRunningProgramByDefault()
    {
        var system = new FakeSystem();

        await Assert.ThrowsAnyAsync<Exception>(() =>
            new ActionRunner(system, system).RunAsync(new LaunchAction(@"C:\absent\Programme.exe")));
        Assert.Null(system.Activated);
    }
}
