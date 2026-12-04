using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;
using Luma.Core;
using Microsoft.Win32;

namespace Luma.Focus;

public sealed record FocusSnapshot(
    double Energy,
    double DisplayEnergy,
    EnergyTrend Trend,
    bool DisplayDraining,
    bool DisplayRestoring,
    IReadOnlyList<DetectedItem> Causes,
    bool Studying,
    double StudyQualifiedSeconds,
    double StudyTargetSeconds,
    string StudyNote,
    bool BrowserUnknown,
    string BrowserNote,
    bool HelperConnected,
    bool Preview,
    bool MonitoringEnabled,
    bool StudyPaused = false)
{
    /// <summary>Study is running right now (started and not paused): the only time Luma glows.</summary>
    public bool StudyActive => Studying && !StudyPaused;
    public string Mood => EnergyModel.Mood(DisplayEnergy);
    public string CauseText => Causes.Count == 0 ? "" : string.Join(", ", Causes.Select(c => c.Kind == "site" && c.Count > 1 ? $"{c.Display} ({c.Count} tabs)" : c.Display));
}

/// <summary>
/// Owns the single persisted energy value and Study sessions. Ticks once per second with a
/// monotonic clock, pauses on lock/sleep, never charges an interval it didn't observe, and
/// never fabricates elapsed focus after a restart.
/// </summary>
public sealed class FocusEngine : IDisposable
{
    private sealed class Persisted
    {
        public double Energy { get; set; } = 100;
        public bool Studying { get; set; }
        public double StudyQualifiedSeconds { get; set; }
        public double StudyTargetSeconds { get; set; }
        public bool StudyPaused { get; set; }
        public DateTime SavedUtc { get; set; }
    }

    private const double MaxTickSeconds = 5;
    private readonly SettingsStore _store;
    private readonly DistractionMonitor _monitor;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _previewTimer;
    private FocusSnapshot _liveSnapshot;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly string _path;
    private double _last;
    private double _energy = 100;
    private bool _locked, _suspended;
    private bool _studying, _studyPaused;
    private double _studyQualified, _studyTarget;
    private double _lastSave;
    private EnergyTrend _lastTrend = EnergyTrend.Holding;
    private double? _previewStart;
    private bool _disposed;

    private const double PreviewLegSeconds = 24;
    public const double PreviewSeconds = 2 * PreviewLegSeconds + 2;

    private readonly StudyTracker _history;

    public FocusEngine(SettingsStore store, DistractionMonitor monitor, Dispatcher ui, string path = null, string historyPath = null)
    {
        _store = store;
        _monitor = monitor;
        _path = path ?? LumaPaths.Energy;
        _history = new StudyTracker(historyPath ?? LumaPaths.StudyHistory);
        _timer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        _previewTimer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(120) };
        _previewTimer.Tick += (_, _) => PublishDisplay();
    }

    public FocusSnapshot Snapshot { get; private set; }
    /// <summary>Local study history (sessions and per-day totals) for the Study page.</summary>
    public StudyTracker History => _history;
    public DistractionMonitor Monitor => _monitor;

    public event Action<FocusSnapshot> Changed;
    public event Action<FocusSnapshot> DrainStarted;
    public event Action StudyCompleted;

    public void Start()
    {
        Load();
        _history.Load(_studying, _studyTarget, _studyQualified, _energy);
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerMode;
        _last = _clock.Elapsed.TotalSeconds;
        Tick();
        _timer.Start();
    }

    public void StartStudy(int? minutes = null)
    {
        _studying = true;
        _studyPaused = false;
        _studyQualified = 0;
        _studyTarget = Math.Clamp(minutes ?? _store.Current.Focus.StudyMinutes, 1, 600) * 60.0;
        _history.Begin(_studyTarget, _energy);
        Log.Info($"Study started ({_studyTarget / 60:0} min)");
        Save();
        Tick(force: true);
    }

    /// <summary>Explicit pause: the session stays, nothing restores and no focus time counts.</summary>
    public void PauseStudy()
    {
        if (!_studying || _studyPaused) return;
        _studyPaused = true;
        Log.Info($"Study paused at {_studyQualified / 60:0.0} qualifying minutes");
        Save();
        Tick(force: true);
    }

    public void ResumeStudy()
    {
        if (!_studying || !_studyPaused) return;
        _studyPaused = false;
        Log.Info("Study resumed");
        Save();
        Tick(force: true);
    }

    public void EndStudy()
    {
        if (!_studying) return;
        _studying = false;
        _studyPaused = false;
        _history.End("ended", _energy);
        Log.Info($"Study ended after {_studyQualified / 60:0.0} qualifying minutes");
        Save();
        Tick(force: true);
    }

    /// <summary>Accelerated, clearly labelled visual preview. Never touches the saved energy.</summary>
    public void StartPreview()
    {
        _previewStart = _clock.Elapsed.TotalSeconds;
        _previewTimer.Start();
        PublishDisplay();
    }

    public void StopPreview()
    {
        _previewStart = null;
        _previewTimer.Stop();
        PublishDisplay();
    }

    public void Refresh() => Tick(force: true);

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        _locked = e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect
            || (_locked && e.Reason is not (SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect or SessionSwitchReason.SessionLogon));
        _last = _clock.Elapsed.TotalSeconds; // never charge the locked interval
    }

    private void OnPowerMode(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) { _suspended = true; Save(); }
        else if (e.Mode == PowerModes.Resume) _suspended = false;
        _last = _clock.Elapsed.TotalSeconds; // resume never charges the overnight interval
    }

    private void Tick(bool force = false)
    {
        if (_disposed) return;
        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _last, 0, MaxTickSeconds); // a stalled timer is a gap, not focus time
        _last = now;
        var settings = _store.Current;
        var monitoring = settings.Focus.Enabled && settings.Privacy.FocusMonitoring;
        ScanResult scan;
        try { scan = monitoring ? _monitor.Scan(settings.Focus, settings.Privacy.BrowserReporting) : new ScanResult(Array.Empty<DetectedItem>(), false, "", _monitor.HelperConnected); }
        catch (Exception ex)
        {
            Log.Warn("Distraction scan failed: " + ex.GetType().Name);
            scan = new ScanResult(Array.Empty<DetectedItem>(), true, "Couldn't check open apps right now.", false);
        }

        var inputs = new EnergyInputs(
            Distracted: scan.Items.Count > 0,
            Studying: _studying && !_studyPaused,
            MonitoringUnknown: scan.BrowserUnknown,
            Paused: _locked || _suspended || !monitoring);
        var trend = EnergyModel.TrendFor(inputs);
        var energyBefore = _energy;
        var wasStudying = _studying;
        var wasPaused = _studying && _studyPaused;
        _energy = EnergyModel.Step(_energy, dt, inputs, settings.Focus.FullDrainMinutes * 60.0);

        string note = "";
        if (_studying && _studyPaused)
        {
            note = "Paused. Resume Study to keep restoring Luma's glow";
        }
        else if (_studying)
        {
            if (EnergyModel.QualifiesForStudy(inputs)) _studyQualified += dt;
            note = trend switch
            {
                EnergyTrend.Draining => "Paused while " + string.Join(", ", scan.Items.Select(i => i.Display)) + (scan.Items.Count == 1 ? " is" : " are") + " open",
                EnergyTrend.Paused when _locked => "Paused while your PC is locked",
                EnergyTrend.Paused when !monitoring => "Paused: focus monitoring is off",
                EnergyTrend.Paused => "Paused",
                EnergyTrend.Frozen => "Paused: " + scan.BrowserNote,
                _ => _energy >= 100 ? "Fully restored — keep going to finish the session" : "Restoring Luma's glow",
            };
            if (_studyQualified >= _studyTarget && _studyTarget > 0)
            {
                _studying = false;
                _studyPaused = false;
                _history.Record(dt, true, false, EnergyModel.QualifiesForStudy(inputs), trend == EnergyTrend.Draining, scan.Items, energyBefore, _energy, _studyQualified);
                _history.End("completed", _energy);
                energyBefore = _energy;
                dt = 0; // already recorded above
                note = "Session complete";
                Log.Info("Study session completed");
                StudyCompleted?.Invoke();
                Save();
            }
        }

        _history.Record(dt, wasStudying && _studying && !wasPaused, wasPaused, wasStudying && !wasPaused && EnergyModel.QualifiesForStudy(inputs),
            trend == EnergyTrend.Draining, scan.Items, energyBefore, _energy, _studyQualified);

        if (trend == EnergyTrend.Draining && _lastTrend != EnergyTrend.Draining && _previewStart == null)
            DrainStarted?.Invoke(Snapshot);

        _lastTrend = trend;
        _liveSnapshot = new FocusSnapshot(_energy, _energy, trend, trend == EnergyTrend.Draining,
            trend == EnergyTrend.Restoring && _energy < 100, scan.Items, _studying, _studyQualified, _studyTarget,
            note, scan.BrowserUnknown, scan.BrowserNote, scan.HelperConnected, false, monitoring, _studying && _studyPaused);
        if (now - _lastSave > 15 || force) { _lastSave = now; Save(); }
        PublishDisplay();
    }

    // Preview ticks project the last real snapshot. They never scan, count focus time or save.
    private void PublishDisplay()
    {
        if (_liveSnapshot == null) return;
        Snapshot = _liveSnapshot;
        if (_previewStart is { } start)
        {
            var elapsed = _clock.Elapsed.TotalSeconds - start;
            if (elapsed >= PreviewSeconds)
            {
                _previewStart = null;
                _previewTimer.Stop();
            }
            else Snapshot = PreviewAt(_liveSnapshot, elapsed);
        }
        Changed?.Invoke(Snapshot);
    }

    internal static FocusSnapshot PreviewAt(FocusSnapshot live, double elapsed)
    {
        bool drain = elapsed < PreviewLegSeconds;
        bool restore = elapsed >= PreviewSeconds - PreviewLegSeconds;
        double level = drain ? 1 - elapsed / PreviewLegSeconds
            : restore ? (elapsed - (PreviewSeconds - PreviewLegSeconds)) / PreviewLegSeconds : 0;
        return live with { DisplayEnergy = 100 * Math.Clamp(level, 0, 1), DisplayDraining = drain,
            DisplayRestoring = restore, Preview = true };
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var saved = JsonSerializer.Deserialize<Persisted>(File.ReadAllText(_path));
            if (saved == null) return;
            _energy = EnergyModel.Clamp(saved.Energy);
            _studying = saved.Studying;
            _studyPaused = saved.Studying && saved.StudyPaused;
            _studyQualified = Math.Max(0, saved.StudyQualifiedSeconds);
            _studyTarget = Math.Max(0, saved.StudyTargetSeconds);
            // Restarting never adds elapsed focus: the session resumes from what was counted.
        }
        catch (Exception ex) { Log.Warn("Energy file unreadable; starting at full glow. " + ex.GetType().Name); }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(new Persisted
            {
                Energy = Math.Round(_energy, 4), Studying = _studying, StudyQualifiedSeconds = _studyQualified,
                StudyTargetSeconds = _studyTarget, StudyPaused = _studyPaused, SavedUtc = DateTime.UtcNow,
            });
            File.WriteAllText(_path + ".tmp", json);
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (Exception ex) { Log.Warn("Energy save failed: " + ex.GetType().Name); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _previewTimer.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerMode;
        Save();
        _history.Flush();
    }
}
