using EspDeck.Core.Actions;
using EspDeck.Core.Obs;
using EspDeck.Core.Profiles;
using EspDeck.Core.Sync;
using EspDeck.Core.Timers;

namespace EspDeck.Core.Tests;

public sealed class TimerTests
{
    private DateTime _now = new(2026, 12, 18, 20, 0, 0, DateTimeKind.Utc);

    private CountdownTimer NewTimer(bool autoStart = true) =>
        new(() => _now) { Settings = new TimerSettings(AutoStart: autoStart) };

    [Theory]
    [InlineData("hh:mm:ss", 3930, "01:05:30")]
    [InlineData("h:mm:ss", 3930, "1:05:30")]
    [InlineData("mm:ss", 3930, "65:30")]
    [InlineData("m:ss", 125, "2:05")]
    [InlineData("ss", 125, "125")]
    [InlineData("\"Retour dans \"mm:ss", 125, "Retour dans 02:05")]
    [InlineData("", 59, "00:00:59")]
    public void Format_FollowsThePattern(string format, int seconds, string expected) =>
        Assert.Equal(expected, CountdownTimer.Format(TimeSpan.FromSeconds(seconds), format));

    [Fact]
    public void Add_StartsAndCountsDown()
    {
        var timer = NewTimer();
        timer.Run(new TimerAction(TimerCommand.Add, 5));
        Assert.True(timer.State.Running);
        Assert.Equal("00:05:00", timer.Text);

        _now += TimeSpan.FromSeconds(61.5);
        Assert.Equal("00:03:59", timer.Text);

        timer.Run(new TimerAction(TimerCommand.Add, 10));
        Assert.Equal("00:13:59", timer.Text);
    }

    [Fact]
    public void Add_WithoutAutoStart_WaitsForStart()
    {
        var timer = NewTimer(autoStart: false);
        timer.Run(new TimerAction(TimerCommand.Add, 15));
        _now += TimeSpan.FromMinutes(1);
        Assert.Equal(new TimerState(TimeSpan.FromMinutes(15), false, false), timer.State);

        timer.Run(new TimerAction(TimerCommand.StartPause));
        _now += TimeSpan.FromMinutes(1);
        Assert.Equal("00:14:00", timer.Text);

        timer.Run(new TimerAction(TimerCommand.StartPause));
        _now += TimeSpan.FromMinutes(5);
        Assert.Equal("00:14:00", timer.Text);
        Assert.False(timer.State.Running);
    }

    [Fact]
    public void Set_ReplacesTheRemainingTime()
    {
        var timer = NewTimer();
        timer.Run(new TimerAction(TimerCommand.Add, 30));
        timer.Run(new TimerAction(TimerCommand.Set, 5));
        Assert.Equal("00:05:00", timer.Text);
        Assert.True(timer.State.Running);
    }

    [Fact]
    public void Subtract_StopsAtZero()
    {
        var timer = NewTimer();
        timer.Run(new TimerAction(TimerCommand.Add, 10));
        timer.Run(new TimerAction(TimerCommand.Subtract, 5));
        Assert.Equal("00:05:00", timer.Text);
        timer.Run(new TimerAction(TimerCommand.Subtract, 15));
        Assert.True(timer.State.IsIdle);
    }

    [Fact]
    public void End_ShowsTheEndText_UntilReset()
    {
        var timer = NewTimer();
        timer.Settings = timer.Settings with { EndText = "C'est l'heure !" };
        timer.Run(new TimerAction(TimerCommand.Set, 5));
        _now += TimeSpan.FromMinutes(6);
        Assert.Equal(new TimerState(TimeSpan.Zero, false, true), timer.State);
        Assert.Equal("C'est l'heure !", timer.Text);

        timer.Run(new TimerAction(TimerCommand.Reset));
        Assert.Equal("00:00:00", timer.Text);
    }

    [Fact]
    public void File_IsRewrittenOnlyWhenTheTextChanges()
    {
        var folder = Directory.CreateTempSubdirectory("espdeck-timer").FullName;
        try
        {
            var timer = NewTimer();
            var file = new TimerFile(timer, Path.Combine(folder, "minuteur.txt"));
            Assert.Equal("00:00:00", file.Update());
            timer.Run(new TimerAction(TimerCommand.Add, 5));
            file.Update();
            Assert.Equal("00:05:00", File.ReadAllText(file.Path));
            var written = File.GetLastWriteTimeUtc(file.Path);
            File.SetLastWriteTimeUtc(file.Path, written.AddDays(-1));
            file.Update();
            Assert.Equal(written.AddDays(-1), File.GetLastWriteTimeUtc(file.Path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Runner_DrivesTheTimer_AndTheButtonShowsIt()
    {
        var timer = NewTimer();
        var runner = new ActionRunner(new NoInput(), new NoWindows(), timer: timer);
        await runner.RunAsync(new MultiAction([new TimerAction(TimerCommand.Reset), new TimerAction(TimerCommand.Add, 10)]));
        Assert.Equal("00:10:00", timer.Text);

        var profile = new Profile
        {
            Pages = [new PageDef
            {
                Id = "p",
                Buttons = [new ButtonDef { Id = "go", Action = new TimerAction(TimerCommand.StartPause) },
                           new ButtonDef { Id = "add", Action = new TimerAction(TimerCommand.Add, 5) }],
            }],
        };
        var looks = ButtonLooks.Compute(profile, new ObsState(), _now, timer.State);
        Assert.Equal(new ButtonLook("alert", "10:00"), Assert.Single(looks).Value);

        timer.Run(new TimerAction(TimerCommand.StartPause));
        Assert.Equal("accent", ButtonLooks.Compute(profile, new ObsState(), _now, timer.State)["go"].Style);
        timer.Run(new TimerAction(TimerCommand.Reset));
        Assert.Empty(ButtonLooks.Compute(profile, new ObsState(), _now, timer.State));
    }

    [Fact]
    public void TimerAction_SurvivesTheProfileFile()
    {
        var profile = new Profile { Pages = [new PageDef { Id = "p", Buttons = [new ButtonDef { Id = "b", Action = new TimerAction(TimerCommand.Set, 5) }] }] };
        var json = ProfileStore.Serialize(profile);
        Assert.Contains("\"timer\"", json);
        Assert.Equal(new TimerAction(TimerCommand.Set, 5), ProfileStore.Deserialize(json).Pages[0].Buttons[0].Action);
    }

    private sealed class NoInput : IInputSimulator
    {
        public void SendHotkey(Hotkey hotkey) { }
        public void SendMedia(MediaCommand command) { }
    }

    private sealed class NoWindows : IWindowActivator
    {
        public bool TryActivate(string program) => false;
    }
}
