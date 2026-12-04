using System.Text.Json;
using System.Text.Json.Serialization;
using Luma.Core;

namespace Luma.Focus;

public sealed class StudySessionRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public DateTime StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public double TargetSeconds { get; set; }
    /// <summary>Distraction-free, unpaused, unlocked time: the same counter that restores Luma.</summary>
    public double FocusedSeconds { get; set; }
    public double PausedSeconds { get; set; }
    public double DistractedSeconds { get; set; }
    public double EnergyStart { get; set; }
    public double EnergyEnd { get; set; }
    /// <summary>completed | ended | interrupted; null while the session is running.</summary>
    public string Outcome { get; set; }
    public Dictionary<string, double> Distractions { get; set; } = new();
    [JsonIgnore] public bool Running => Outcome == null;
}

public sealed class StudyDay
{
    /// <summary>Local calendar day, yyyy-MM-dd.</summary>
    public string Date { get; set; } = "";
    public double FocusedSeconds { get; set; }
    public double DrainSeconds { get; set; }
    public double EnergyLost { get; set; }
    public double EnergyRestored { get; set; }
    public int SessionsStarted { get; set; }
    public int SessionsCompleted { get; set; }
    /// <summary>Seconds each configured distraction was open while it drained Luma.</summary>
    public Dictionary<string, double> Distractions { get; set; } = new();
}

public sealed record StudySummary(double FocusedSeconds, double DrainSeconds, int SessionsStarted, int SessionsCompleted, double EnergyRestored, double EnergyLost);

/// <summary>
/// Local study history: one record per Study session plus per-day totals, measured by the focus
/// engine's own 1-second loop (locked/asleep time is never counted). Stored only on this PC in
/// study-history.json; nothing about it is uploaded.
/// </summary>
public sealed class StudyTracker
{
    private sealed class Data
    {
        public List<StudySessionRecord> Sessions { get; set; } = new();
        public List<StudyDay> Days { get; set; } = new();
    }

    private const int MaxSessions = 300, MaxDays = 120;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private Data _data = new();
    private bool _dirty;
    private DateTime _lastSaveUtc = DateTime.MinValue;

    public StudyTracker(string path) => _path = path;

    /// <summary>Local wall clock; injectable for tests.</summary>
    public Func<DateTime> Now { get; set; } = () => DateTime.Now;
    public int Version { get; private set; }

    public StudySessionRecord Current => _data.Sessions.LastOrDefault(s => s.Running);
    public IReadOnlyList<StudySessionRecord> Sessions => _data.Sessions;
    public IReadOnlyList<StudyDay> Days => _data.Days;

    /// <summary>Reads history and reconciles it with the focus engine's persisted Study state.</summary>
    public void Load(bool studying, double targetSeconds, double focusedSeconds, double energy)
    {
        try
        {
            if (File.Exists(_path)) _data = JsonSerializer.Deserialize<Data>(File.ReadAllText(_path)) ?? new Data();
        }
        catch (Exception ex)
        {
            Log.Warn("Study history unreadable; starting a new one. " + ex.GetType().Name);
            try { File.Copy(_path, _path + ".corrupt", overwrite: true); } catch { }
            _data = new Data();
        }
        _data.Sessions ??= new();
        _data.Days ??= new();
        var running = _data.Sessions.Where(s => s.Running).ToList();
        // Only the newest running record can still be the live session; anything else was cut off.
        foreach (var stale in running.Take(Math.Max(0, running.Count - (studying ? 1 : 0))))
        {
            stale.Outcome = "interrupted";
            stale.EndedUtc ??= stale.StartedUtc + TimeSpan.FromSeconds(stale.FocusedSeconds + stale.PausedSeconds + stale.DistractedSeconds);
        }
        if (studying && Current == null)
        {
            _data.Sessions.Add(new StudySessionRecord
            {
                StartedUtc = DateTime.UtcNow, TargetSeconds = targetSeconds, FocusedSeconds = focusedSeconds,
                EnergyStart = energy, EnergyEnd = energy,
            });
        }
        Version++;
        Save();
    }

    public void Begin(double targetSeconds, double energy)
    {
        if (Current is { } previous) Close(previous, "ended", energy);
        _data.Sessions.Add(new StudySessionRecord
        {
            StartedUtc = DateTime.UtcNow, TargetSeconds = targetSeconds, EnergyStart = energy, EnergyEnd = energy,
        });
        Today().SessionsStarted++;
        Trim();
        Version++;
        Save();
    }

    public void End(string outcome, double energy)
    {
        if (Current is not { } session) return;
        Close(session, outcome, energy);
        Version++;
        Save();
    }

    private void Close(StudySessionRecord session, string outcome, double energy)
    {
        session.Outcome = outcome;
        session.EndedUtc = DateTime.UtcNow;
        session.EnergyEnd = energy;
        if (outcome == "completed") Today().SessionsCompleted++;
    }

    /// <summary>One focus-loop step. Only real, observed intervals reach this (never preview time).</summary>
    public void Record(double dt, bool studying, bool paused, bool qualifies, bool draining,
        IReadOnlyList<DetectedItem> causes, double energyBefore, double energyAfter, double focusedTotal)
    {
        if (dt <= 0 || double.IsNaN(dt)) return;
        var day = Today();
        if (qualifies) day.FocusedSeconds += dt;
        if (draining)
        {
            day.DrainSeconds += dt;
            foreach (var cause in causes ?? Array.Empty<DetectedItem>())
                day.Distractions[cause.Display] = day.Distractions.GetValueOrDefault(cause.Display) + dt;
        }
        day.EnergyLost += Math.Max(0, energyBefore - energyAfter);
        day.EnergyRestored += Math.Max(0, energyAfter - energyBefore);

        if ((studying || paused) && Current is { } session)
        {
            session.FocusedSeconds = focusedTotal;
            if (paused) session.PausedSeconds += dt;
            if (draining)
            {
                session.DistractedSeconds += dt;
                foreach (var cause in causes ?? Array.Empty<DetectedItem>())
                    session.Distractions[cause.Display] = session.Distractions.GetValueOrDefault(cause.Display) + dt;
            }
            session.EnergyEnd = energyAfter;
        }
        _dirty = true;
        if (DateTime.UtcNow - _lastSaveUtc > TimeSpan.FromSeconds(30)) Save();
    }

    public StudySummary Summarize(DateTime fromLocal, DateTime toLocalInclusive)
    {
        var from = fromLocal.Date;
        var to = toLocalInclusive.Date;
        var days = _data.Days.Where(d => DateTime.TryParse(d.Date, out var date) && date >= from && date <= to).ToList();
        return new StudySummary(days.Sum(d => d.FocusedSeconds), days.Sum(d => d.DrainSeconds), days.Sum(d => d.SessionsStarted),
            days.Sum(d => d.SessionsCompleted), days.Sum(d => d.EnergyRestored), days.Sum(d => d.EnergyLost));
    }

    public StudySummary TodaySummary() => Summarize(Now(), Now());
    public StudySummary WeekSummary() => Summarize(Now().AddDays(-6), Now());

    /// <summary>Focused minutes for each of the last <paramref name="count"/> days, oldest first.</summary>
    public IReadOnlyList<(DateTime Day, double FocusedSeconds, double DrainSeconds)> LastDays(int count)
    {
        var today = Now().Date;
        return Enumerable.Range(0, count).Select(i => today.AddDays(i - count + 1)).Select(day =>
        {
            var d = Find(day);
            return (day, d?.FocusedSeconds ?? 0, d?.DrainSeconds ?? 0);
        }).ToList();
    }

    /// <summary>Consecutive days with at least one completed session, ending today (or yesterday if today has none yet).</summary>
    public int Streak()
    {
        var day = Now().Date;
        if ((Find(day)?.SessionsCompleted ?? 0) == 0) day = day.AddDays(-1);
        var streak = 0;
        while ((Find(day)?.SessionsCompleted ?? 0) > 0) { streak++; day = day.AddDays(-1); }
        return streak;
    }

    public IReadOnlyList<(string Name, double Seconds)> TopDistractions(int days, int count)
    {
        var from = Now().Date.AddDays(-(days - 1));
        return _data.Days.Where(d => DateTime.TryParse(d.Date, out var date) && date >= from)
            .SelectMany(d => d.Distractions)
            .GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.Sum(p => p.Value)))
            .OrderByDescending(p => p.Item2)
            .Take(count)
            .ToList();
    }

    public void Clear(bool keepCurrent)
    {
        var current = keepCurrent ? Current : null;
        _data = new Data();
        if (current != null) _data.Sessions.Add(current);
        Version++;
        Save();
    }

    public void Flush() { if (_dirty) Save(); }

    private StudyDay Find(DateTime day)
    {
        var key = day.ToString("yyyy-MM-dd");
        return _data.Days.FirstOrDefault(d => d.Date == key);
    }

    private StudyDay Today()
    {
        var day = Now().Date;
        var found = Find(day);
        if (found != null) return found;
        found = new StudyDay { Date = day.ToString("yyyy-MM-dd") };
        _data.Days.Add(found);
        Trim();
        return found;
    }

    private void Trim()
    {
        if (_data.Days.Count > MaxDays) _data.Days.RemoveRange(0, _data.Days.Count - MaxDays);
        if (_data.Sessions.Count > MaxSessions) _data.Sessions.RemoveRange(0, _data.Sessions.Count - MaxSessions);
    }

    private void Save()
    {
        _lastSaveUtc = DateTime.UtcNow;
        _dirty = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_data, Json));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (Exception ex) { Log.Warn("Study history save failed: " + ex.GetType().Name); }
    }
}
