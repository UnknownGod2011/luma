namespace KeyboardWtf;
using System.Diagnostics;
internal static class AppLog
{
    private static readonly object Lock = new();
    private static string _logFile;
    // Luma: bounded log. The file rotates at MaxBytes, and a line that repeats within
    // RepeatWindow is written once, then summarized, so a hot loop can't fill the disk.
    private const long MaxBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(60);
    private static readonly Dictionary<string, (DateTime First, int Suppressed)> Recent = new();
    public static void Init()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Luma", "logs");
        Directory.CreateDirectory(dir);
        _logFile = Path.Combine(dir, "luma.log");
        RotateIfLarge(MaxBytes / 2);
        Info("Luma logging started");
    }
    public static void Verbose(string text) => Write("VERBOSE", text);
    public static void Verbose(Exception ex, string text) => Write("VERBOSE", $"{text}: {ex.Message}");
    public static void Info(string text) => Write("INFO", text);
    public static void Info(Exception ex, string text) => Write("INFO", $"{text}: {ex.Message}");
    public static void Warning(string text) => Write("WARN", text);
    public static void Warning(Exception ex, string text) => Write("WARN", $"{text}: {ex.Message}");
    public static void Error(string text) => Write("ERROR", text);
    public static void Error(Exception ex, string text) => Write("ERROR", $"{text}: {ex.Message}");
    // Luma: first occurrence of an unexpected exception gets its stack trace (no user content).
    public static void ErrorWithStack(Exception ex, string text) =>
        Write("ERROR", $"{text}: {ex.GetType().Name}: {ex.Message}", detail: ex.StackTrace);
    private static void Write(string level, string text, string detail = null)
    {
        var now = DateTime.UtcNow;
        string summary = null;
        lock (Lock)
        {
            var key = level + text;
            if (Recent.TryGetValue(key, out var seen) && now - seen.First < RepeatWindow)
            {
                Recent[key] = (seen.First, seen.Suppressed + 1);
                return;
            }
            if (seen.Suppressed > 0) summary = $"(previous line repeated {seen.Suppressed} more times)";
            Recent[key] = (now, 0);
            if (Recent.Count > 256)
                foreach (var stale in Recent.Where(r => now - r.Value.First >= RepeatWindow).Select(r => r.Key).ToList())
                    Recent.Remove(stale);
        }
        var line = $"{DateTimeOffset.Now:O} [{level}] {text}";
        if (summary != null) line = $"{DateTimeOffset.Now:O} [{level}] {summary}{Environment.NewLine}{line}";
        if (!string.IsNullOrEmpty(detail)) line += Environment.NewLine + detail;
        Debug.WriteLine(line);
        if (string.IsNullOrEmpty(_logFile))
            return;
        try
        {
            lock (Lock)
            {
                RotateIfLarge(MaxBytes);
                File.AppendAllText(_logFile, line + Environment.NewLine);
            }
        }
        catch
        {
            // Logging must never interrupt a voice command.
        }
    }
    private static void RotateIfLarge(long limit)
    {
        try
        {
            var info = new FileInfo(_logFile);
            if (!info.Exists || info.Length < limit) return;
            File.Copy(_logFile, Path.ChangeExtension(_logFile, ".old.log"), overwrite: true);
            File.WriteAllText(_logFile, "");
        }
        catch
        {
        }
    }
}
