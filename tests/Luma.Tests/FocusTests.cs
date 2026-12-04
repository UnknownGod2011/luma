using Luma.Focus;

namespace Luma.Tests;

public class EnergyModelTests
{
    private const double FullDrain = 90 * 60; // default: 90 minutes from 100 to 0

    [Fact]
    public void Drains_at_100_over_full_drain_time_while_a_distraction_is_open()
    {
        var e = EnergyModel.Step(100, 45 * 60, new EnergyInputs(Distracted: true, Studying: false, MonitoringUnknown: false, Paused: false), FullDrain);
        Assert.Equal(50, e, 6);
    }

    [Fact]
    public void Drain_wins_over_study()
    {
        var inputs = new EnergyInputs(Distracted: true, Studying: true, MonitoringUnknown: false, Paused: false);
        Assert.Equal(EnergyTrend.Draining, EnergyModel.TrendFor(inputs));
        Assert.True(EnergyModel.Step(60, 60, inputs, FullDrain) < 60);
        Assert.False(EnergyModel.QualifiesForStudy(inputs));
    }

    [Fact]
    public void Study_restores_at_the_same_rate_it_drains_and_never_instantly()
    {
        var study = new EnergyInputs(Distracted: false, Studying: true, MonitoringUnknown: false, Paused: false);
        var oneSecond = EnergyModel.Step(40, 1, study, FullDrain);
        Assert.Equal(40 + 100.0 / FullDrain, oneSecond, 9);
        Assert.Equal(90, EnergyModel.Step(40, 45 * 60, study, FullDrain), 6);
        Assert.Equal(100.0, EnergyModel.Step(99, 3600, study, FullDrain)); // clamped
    }

    [Fact]
    public void Holds_when_nothing_is_open_and_study_is_off()
    {
        var idle = new EnergyInputs(false, false, false, false);
        Assert.Equal(EnergyTrend.Holding, EnergyModel.TrendFor(idle));
        Assert.Equal(37.0, EnergyModel.Step(37, 600, idle, FullDrain));
    }

    [Fact]
    public void Lock_or_sleep_pauses_everything()
    {
        var paused = new EnergyInputs(Distracted: true, Studying: true, MonitoringUnknown: false, Paused: true);
        Assert.Equal(EnergyTrend.Paused, EnergyModel.TrendFor(paused));
        Assert.Equal(70.0, EnergyModel.Step(70, 3600, paused, FullDrain));
    }

    [Fact]
    public void Unknown_browser_state_freezes_instead_of_guessing()
    {
        var unknown = new EnergyInputs(Distracted: false, Studying: true, MonitoringUnknown: true, Paused: false);
        Assert.Equal(EnergyTrend.Frozen, EnergyModel.TrendFor(unknown));
        Assert.Equal(55.0, EnergyModel.Step(55, 600, unknown, FullDrain));
    }

    [Theory]
    [InlineData(double.NaN, 100)]
    [InlineData(-5, 0)]
    [InlineData(140, 100)]
    public void Clamp_keeps_energy_in_range(double value, double expected) => Assert.Equal(expected, EnergyModel.Clamp(value));
}

public class DomainMatcherTests
{
    [Theory]
    [InlineData("https://www.Instagram.com/reels/abc", "instagram.com")]
    [InlineData("youtube.com", "youtube.com")]
    [InlineData("*.netflix.com", "netflix.com")]
    [InlineData("not a domain", "")]
    [InlineData("localhost", "localhost")]
    [InlineData("intranet", "")]
    public void Normalizes_hostnames(string input, string expected) => Assert.Equal(expected, DomainMatcher.Normalize(input));

    [Theory]
    [InlineData("m.youtube.com", "youtube.com", true)]
    [InlineData("youtube.com", "youtube.com", true)]
    [InlineData("notyoutube.com", "youtube.com", false)]
    [InlineData("youtube.com.evil.example", "youtube.com", false)]
    public void Matches_domain_and_subdomains_only(string host, string domain, bool expected) => Assert.Equal(expected, DomainMatcher.Matches(host, domain));
}

public class StudyTrackerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("luma-study-").FullName;
    private string PathFor() => Path.Combine(_dir, "study-history.json");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static readonly DetectedItem Paint = new("app", "mspaint.exe", "Paint", 1);

    [Fact]
    public void Records_a_completed_session_and_day_totals()
    {
        var now = new DateTime(2026, 12, 4, 10, 0, 0);
        var t = new StudyTracker(PathFor()) { Now = () => now };
        t.Load(studying: false, 0, 0, 80);
        t.Begin(25 * 60, 80);
        for (var i = 1; i <= 60; i++) t.Record(1, studying: true, paused: false, qualifies: true, draining: false, Array.Empty<DetectedItem>(), 80, 80.01, i);
        t.Record(30, studying: true, paused: false, qualifies: false, draining: true, new[] { Paint }, 80.6, 80, 60);
        t.End("completed", 81);

        var session = Assert.Single(t.Sessions);
        Assert.Equal("completed", session.Outcome);
        Assert.Equal(60, session.FocusedSeconds, 6);
        Assert.Equal(30, session.DistractedSeconds, 6);
        Assert.Equal(30, session.Distractions["Paint"], 6);
        var today = t.TodaySummary();
        Assert.Equal(60, today.FocusedSeconds, 6);
        Assert.Equal(30, today.DrainSeconds, 6);
        Assert.Equal(1, today.SessionsCompleted);
        Assert.Equal(1, t.Streak());
        Assert.Equal("Paint", t.TopDistractions(7, 3)[0].Name);
    }

    [Fact]
    public void A_running_session_survives_a_restart_and_a_stale_one_is_marked_interrupted()
    {
        var now = new DateTime(2026, 12, 4, 10, 0, 0);
        var first = new StudyTracker(PathFor()) { Now = () => now };
        first.Load(false, 0, 0, 50);
        first.Begin(1500, 50);
        first.Record(10, true, false, true, false, Array.Empty<DetectedItem>(), 50, 50.1, 10);
        first.Flush();

        var resumed = new StudyTracker(PathFor()) { Now = () => now };
        resumed.Load(studying: true, 1500, 10, 50.1);
        Assert.NotNull(resumed.Current);
        Assert.Equal(10, resumed.Current.FocusedSeconds, 6);

        var notStudying = new StudyTracker(PathFor()) { Now = () => now };
        notStudying.Load(studying: false, 0, 0, 50.1);
        Assert.Null(notStudying.Current);
        Assert.Equal("interrupted", notStudying.Sessions.Single().Outcome);
    }

    [Fact]
    public void Streak_counts_consecutive_days_with_a_completed_session()
    {
        var day = new DateTime(2026, 12, 1, 9, 0, 0);
        var t = new StudyTracker(PathFor()) { Now = () => day };
        t.Load(false, 0, 0, 100);
        foreach (var d in new[] { 1, 2, 3 })
        {
            day = new DateTime(2026, 12, d, 9, 0, 0);
            t.Begin(60, 100);
            t.End("completed", 100);
        }
        day = new DateTime(2026, 12, 4, 8, 0, 0); // nothing yet today: the streak still counts up to yesterday
        Assert.Equal(3, t.Streak());
        day = new DateTime(2026, 12, 6, 8, 0, 0);
        Assert.Equal(0, t.Streak());
    }

    [Fact]
    public void Clear_keeps_the_running_session()
    {
        var t = new StudyTracker(PathFor());
        t.Load(false, 0, 0, 100);
        t.Begin(60, 100);
        t.Clear(keepCurrent: true);
        Assert.NotNull(t.Current);
        Assert.Empty(t.Days);
    }
}
