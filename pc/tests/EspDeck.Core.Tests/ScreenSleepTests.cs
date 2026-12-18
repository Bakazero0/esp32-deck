using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;

namespace EspDeck.Core.Tests;

public class ScreenSleepTests
{
    private sealed class FakeSession : ISessionWatcher
    {
        public bool Locked;
        public TimeSpan Idle;
        public SessionActivity Read() => new(Locked, Idle);
    }

    private static (ScreenSleep Sleep, FakeSession Session, Action<TimeSpan> Advance) Make(SleepSettings settings)
    {
        var now = new DateTime(2026, 12, 18, 20, 0, 0, DateTimeKind.Utc);
        var session = new FakeSession();
        var sleep = new ScreenSleep(session, () => now) { Settings = settings };
        return (sleep, session, d => now += d);
    }

    [Fact]
    public void SleepsWhenLocked_AndATouchWakesItForAWhile()
    {
        var (sleep, session, advance) = Make(new SleepSettings(OnLock: true));
        Assert.False(sleep.ShouldSleep());
        session.Locked = true;
        Assert.True(sleep.ShouldSleep());

        sleep.Touched();
        Assert.False(sleep.ShouldSleep());
        advance(ScreenSleep.WakeTime);
        Assert.True(sleep.ShouldSleep());

        session.Locked = false;
        Assert.False(sleep.ShouldSleep());
    }

    [Fact]
    public void LockIsIgnoredWhenTurnedOff()
    {
        var (sleep, session, _) = Make(new SleepSettings(OnLock: false));
        session.Locked = true;
        Assert.False(sleep.ShouldSleep());
    }

    [Fact]
    public void SleepsAfterIdle_CountingDeckTouchesAsActivity()
    {
        var (sleep, session, advance) = Make(new SleepSettings(OnLock: false, IdleMinutes: 10));
        session.Idle = TimeSpan.FromMinutes(9);
        Assert.False(sleep.ShouldSleep());
        session.Idle = TimeSpan.FromMinutes(10);
        Assert.True(sleep.ShouldSleep());

        sleep.Touched(); // le deck sert alors que le clavier et la souris ne bougent pas
        session.Idle = TimeSpan.FromMinutes(15);
        Assert.False(sleep.ShouldSleep());
        advance(TimeSpan.FromMinutes(10));
        Assert.True(sleep.ShouldSleep());
    }

    [Fact]
    public void NeverSleepsWithoutSessionOrSettings()
    {
        Assert.False(new ScreenSleep(null) { Settings = new SleepSettings(true, 5) }.ShouldSleep());
        var (sleep, session, _) = Make(new SleepSettings(OnLock: false, IdleMinutes: 0));
        session.Locked = true;
        session.Idle = TimeSpan.FromHours(5);
        Assert.False(sleep.ShouldSleep());
    }

    [Fact]
    public void SettingsSummaryAndLevel()
    {
        Assert.Equal("PC verrouillé", new SleepSettings().Summary);
        Assert.Equal("Jamais", new SleepSettings(false, 0).Summary);
        Assert.Equal("Après 10 min", new SleepSettings(false, 10, true).Summary);
        Assert.Equal("Verrouillé ou 5 min", new SleepSettings(true, 5).Summary);
        Assert.Equal(0, new SleepSettings().Level);
        Assert.Equal(SleepSettings.DimLevel, new SleepSettings(DimOnly: true).Level);
    }

    [Fact]
    public void SettingsAreSavedPerComputer()
    {
        var folder = Directory.CreateTempSubdirectory("espdeck-sleep").FullName;
        try
        {
            var store = new SettingsStore(folder);
            Assert.Equal(new SleepSettings(), store.LoadSleep());
            store.SaveSleep(new SleepSettings(false, 15, true));
            Assert.Equal(new SleepSettings(false, 15, true), new SettingsStore(folder).LoadSleep());
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void WindowsSession_IsReadable()
    {
        if (!OperatingSystem.IsWindows()) return;
        var activity = new WindowsSessionWatcher().Read();
        Assert.False(activity.Locked); // les tests tournent dans une session ouverte
        Assert.True(activity.Idle >= TimeSpan.Zero && activity.Idle < TimeSpan.FromDays(50));
    }
}
