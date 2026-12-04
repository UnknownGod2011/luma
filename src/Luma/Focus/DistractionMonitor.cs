using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Luma.Core;

namespace Luma.Focus;

public sealed record DetectedItem(string Kind, string Key, string Display, int Count);

public sealed record RunningApp(string Executable, string Display);

public sealed record ScanResult(IReadOnlyList<DetectedItem> Items, bool BrowserUnknown, string BrowserNote, bool HelperConnected);

/// <summary>
/// Local, metadata-only detection. Apps: any top-level window (minimized included) whose process
/// image matches a configured executable. Sites: tab hostnames reported by the Luma Browser
/// Helper in Chrome/Edge. Nothing leaves the machine; no screenshots or window titles are used
/// for matching.
/// </summary>
public sealed class DistractionMonitor
{
    private static readonly HashSet<string> SupportedBrowsers = new(StringComparer.OrdinalIgnoreCase) { "chrome.exe", "msedge.exe", "brave.exe" };
    private readonly object _gate = new();
    private sealed record TabReport(string[] Hosts, string ActiveHost, DateTime AtUtc);
    private readonly Dictionary<string, TabReport> _reports = new(StringComparer.Ordinal); // one per browser session
    private readonly Dictionary<uint, string> _exeCache = new();

    public TimeSpan HelperFreshness { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Called (any thread) when a helper reports its open tabs. Chrome and Edge each report under
    /// their own session id, so one browser's report never hides the other's tabs.
    /// </summary>
    public void ReportTabs(string session, IEnumerable<string> hosts, string activeHost)
    {
        var normalized = hosts.Select(DomainMatcher.Normalize).Where(h => h.Length > 0).Distinct().Take(500).ToArray();
        lock (_gate)
        {
            _reports[string.IsNullOrEmpty(session) ? "" : session] = new TabReport(normalized, DomainMatcher.Normalize(activeHost), DateTime.UtcNow);
            foreach (var stale in _reports.Where(r => DateTime.UtcNow - r.Value.AtUtc > HelperFreshness * 3).Select(r => r.Key).ToList())
                _reports.Remove(stale);
        }
    }

    public bool HelperConnected
    {
        get { lock (_gate) return _reports.Values.Any(r => DateTime.UtcNow - r.AtUtc < HelperFreshness); }
    }

    private (string[] Hosts, string Active) FreshTabs()
    {
        lock (_gate)
        {
            var fresh = _reports.Values.Where(r => DateTime.UtcNow - r.AtUtc < HelperFreshness).ToList();
            var hosts = fresh.SelectMany(r => r.Hosts).Distinct(StringComparer.Ordinal).ToArray();
            var active = fresh.OrderByDescending(r => r.AtUtc).Select(r => r.ActiveHost).FirstOrDefault() ?? "";
            return (hosts, active);
        }
    }

    public ScanResult Scan(FocusSettings settings, bool browserReporting)
    {
        var windows = EnumerateAppWindows();
        var foreground = Native.GetForegroundWindow();
        var foregroundExe = windows.FirstOrDefault(w => w.Handle == foreground).Exe ?? ExeForWindow(foreground);
        var items = new List<DetectedItem>();
        var foregroundOnly = settings.Scope == DetectionScope.ForegroundOnly;

        foreach (var app in settings.Apps.Where(a => a.Enabled && !string.IsNullOrWhiteSpace(a.Executable)))
        {
            var exe = app.Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app.Executable : app.Executable + ".exe";
            var count = foregroundOnly
                ? (string.Equals(foregroundExe, exe, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                : windows.Count(w => string.Equals(w.Exe, exe, StringComparison.OrdinalIgnoreCase));
            if (count > 0)
                items.Add(new DetectedItem("app", exe.ToLowerInvariant(), string.IsNullOrWhiteSpace(app.DisplayName) ? exe : app.DisplayName, count));
        }

        var sites = settings.Sites.Where(s => s.Enabled && DomainMatcher.Normalize(s.Domain).Length > 0).ToList();
        var unknown = false;
        var note = "";
        var helper = HelperConnected;
        if (sites.Count > 0)
        {
            var (hosts, active) = FreshTabs();
            var browserOpen = windows.Any(w => SupportedBrowsers.Contains(w.Exe ?? ""));
            if (!browserReporting)
            {
                note = "Site checks are turned off in Privacy & Advanced.";
            }
            else if (helper)
            {
                var browserInFront = SupportedBrowsers.Contains(foregroundExe ?? "");
                foreach (var site in sites)
                {
                    var domain = DomainMatcher.Normalize(site.Domain);
                    var count = foregroundOnly
                        ? (browserInFront && DomainMatcher.Matches(active, domain) ? 1 : 0)
                        : hosts.Count(h => DomainMatcher.Matches(h, domain));
                    if (count > 0) items.Add(new DetectedItem("site", domain, domain, count));
                }
            }
            else if (browserOpen)
            {
                unknown = true;
                note = "A browser is open but the Luma Browser Helper isn't connected, so sites can't be checked.";
            }
        }
        return new ScanResult(items, unknown, note, helper);
    }

    /// <summary>Distinct running apps with windows, for the "add from running apps" picker.</summary>
    public IReadOnlyList<RunningApp> RunningApps()
    {
        var list = new List<RunningApp>();
        foreach (var group in EnumerateAppWindows().Where(w => w.Exe != null).GroupBy(w => w.Exe, StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(group.Key, "luma.exe", StringComparison.OrdinalIgnoreCase)) continue;
            var display = Describe(group.First().Pid) ?? group.First().Title;
            list.Add(new RunningApp(group.Key.ToLowerInvariant(), string.IsNullOrWhiteSpace(display) ? group.Key : display));
        }
        return list.OrderBy(a => a.Display, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string Describe(uint pid)
    {
        try
        {
            var path = ImagePath(pid);
            if (path == null) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            var name = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription : info.ProductName;
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        catch { return null; }
    }

    private readonly record struct AppWindow(IntPtr Handle, uint Pid, string Exe, string Title);

    private List<AppWindow> EnumerateAppWindows()
    {
        var result = new List<AppWindow>();
        var self = (uint)Environment.ProcessId;
        lock (_exeCache)
        {
            if (_exeCache.Count > 400) _exeCache.Clear();
            EnumWindows((hwnd, _) =>
            {
                if (!Native.IsWindowVisible(hwnd)) return true; // minimized windows are still visible
                if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;
                var ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
                if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return true;
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0 && cloaked != DWM_CLOAKED_SHELL)
                    return true;
                var length = GetWindowTextLength(hwnd);
                if (length == 0) return true;
                var pid = Native.WindowProcessId(hwnd);
                if (pid == self) return true;
                var exe = CachedExe(pid);
                if (string.Equals(exe, "applicationframehost.exe", StringComparison.OrdinalIgnoreCase))
                {
                    var hosted = HostedProcess(hwnd, pid);
                    if (hosted == 0) return true; // a suspended UWP frame without a running app
                    pid = hosted;
                    exe = CachedExe(pid);
                }
                var title = new StringBuilder(Math.Min(length + 1, 256));
                GetWindowText(hwnd, title, title.Capacity);
                result.Add(new AppWindow(hwnd, pid, exe, title.ToString()));
                return true;
            }, IntPtr.Zero);
        }
        return result;
    }

    private string CachedExe(uint pid)
    {
        if (_exeCache.TryGetValue(pid, out var exe)) return exe;
        var path = ImagePath(pid);
        exe = path == null ? null : Path.GetFileName(path).ToLowerInvariant();
        _exeCache[pid] = exe;
        return exe;
    }

    private string ExeForWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        lock (_exeCache) return CachedExe(Native.WindowProcessId(hwnd));
    }

    private static uint HostedProcess(IntPtr frame, uint framePid)
    {
        uint found = 0;
        EnumChildWindows(frame, (child, _) =>
        {
            var pid = Native.WindowProcessId(child);
            if (pid != framePid) { found = pid; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static string ImagePath(uint pid)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
        }
        finally { CloseHandle(handle); }
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    private const uint GW_OWNER = 4;
    private const int DWMWA_CLOAKED = 14;
    private const int DWM_CLOAKED_SHELL = 2;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
}
