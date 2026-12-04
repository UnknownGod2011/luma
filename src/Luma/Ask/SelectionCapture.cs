using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using KeyboardWtf.Helpers;
using Luma.Core;

namespace Luma.Ask;

public sealed record SelectionResult(string Text, byte[] ImagePng, IntPtr Window, string App, string WindowTitle, string Method)
{
    public bool HasContent => !string.IsNullOrWhiteSpace(Text) || ImagePng is { Length: > 0 };
}

/// <summary>
/// Reads the user's current selection from the app in front without stealing focus.
/// Order: UI Automation TextPattern (no clipboard) → guarded Ctrl+C. The clipboard path never
/// writes a sentinel, accepts content only after the clipboard sequence number changes after
/// our copy (stale content is never used), retries at most twice, and restores the previous
/// clipboard only if nothing newer replaced it. Terminals are excluded (Ctrl+C interrupts).
/// </summary>
public static class SelectionCapture
{
    public const int MaxChars = 60_000;
    private static int _uiaBusy;

    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "windowsterminal", "wt", "cmd", "powershell", "pwsh", "conhost", "openconsole", "wezterm-gui",
        "alacritty", "mintty", "putty", "kitty", "tabby", "hyper", "warp",
    };

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "brave", "firefox", "opera", "vivaldi", "arc",
    };

    public static async Task<SelectionResult> CaptureAsync(IntPtr window, CancellationToken token)
    {
        if (window == IntPtr.Zero || Native.WindowProcessId(window) == Environment.ProcessId)
            return new SelectionResult(null, null, window, "", "", "none");
        var (app, title) = Describe(window);
        await WaitForModifiersReleasedAsync(token);
        token.ThrowIfCancellationRequested();

        var probe = await TryUiaAsync(window, token);
        if (!Browsers.Contains(app) && !string.IsNullOrWhiteSpace(probe.Text))
            return new SelectionResult(Limit(probe.Text), null, window, app, title, "uia");
        // Ctrl+C interrupts a shell, so terminals (including xterm.js terminals inside editors
        // such as VS Code or Kiro) only ever get the UI Automation read.
        if (Terminals.Contains(app) || probe.TerminalLike)
            return new SelectionResult(string.IsNullOrWhiteSpace(probe.Text) ? null : Limit(probe.Text), null, window, app, title, "uia-terminal");

        var (text, png) = await CopyAsync(window, token);
        if (!string.IsNullOrWhiteSpace(text)) return new SelectionResult(Limit(text), null, window, app, title, "clipboard");
        if (png is { Length: > 0 }) return new SelectionResult(null, png, window, app, title, "clipboard-image");
        return new SelectionResult(null, null, window, app, title, "none");
    }

    public static (string App, string Title) Describe(IntPtr window)
    {
        var title = new StringBuilder(512);
        GetWindowText(window, title, title.Capacity);
        string app = "";
        try
        {
            using var process = Process.GetProcessById((int)Native.WindowProcessId(window));
            app = process.ProcessName;
            if (app.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) app = "app";
        }
        catch { }
        return (app, title.ToString());
    }

    private static string Limit(string text)
    {
        text = text.Replace("\r\n", "\n").Trim('\n', ' ');
        if (text.Length <= MaxChars) return text;
        var cut = char.IsHighSurrogate(text[MaxChars - 1]) ? MaxChars - 1 : MaxChars;
        return text[..cut];
    }

    // ------------------------------------------------------------------ UI Automation

    internal readonly record struct UiaProbe(string Text, bool TerminalLike);

    /// <summary>True for the focused element of a terminal hosted in another app (xterm.js helper textarea).</summary>
    internal static bool IsTerminalElement(string className, string name) =>
        (className ?? "").Contains("xterm", StringComparison.OrdinalIgnoreCase) ||
        (name ?? "").StartsWith("Terminal ", StringComparison.OrdinalIgnoreCase);

    private static async Task<UiaProbe> TryUiaAsync(IntPtr window, CancellationToken token)
    {
        if (Interlocked.CompareExchange(ref _uiaBusy, 1, 0) != 0) return default; // one outstanding query at most
        var read = Task.Run(() =>
        {
            try
            {
                var focused = AutomationElement.FocusedElement;
                if (focused == null) return default;
                if (focused.Current.ProcessId != Native.WindowProcessId(window)) return default;
                var terminal = IsTerminalElement(focused.Current.ClassName, focused.Current.Name);
                if (focused.Current.IsPassword) return new UiaProbe(null, terminal); // never read password fields
                if (!focused.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || pattern is not TextPattern text) return new UiaProbe(null, terminal);
                if (text.SupportedTextSelection == SupportedTextSelection.None) return new UiaProbe(null, terminal);
                var ranges = text.GetSelection();
                if (ranges.Length == 0) return new UiaProbe(null, terminal);
                var sb = new StringBuilder();
                foreach (var range in ranges)
                {
                    sb.Append(range.GetText(MaxChars + 1));
                    if (sb.Length > MaxChars) break;
                }
                return new UiaProbe(sb.ToString(), terminal);
            }
            catch { return default; }
            finally { Interlocked.Exchange(ref _uiaBusy, 0); }
        });
        try { return await read.WaitAsync(TimeSpan.FromMilliseconds(900), token); }
        catch (TimeoutException) { return default; }
    }

    // ------------------------------------------------------------------ clipboard copy

    private static async Task<(string Text, byte[] Png)> CopyAsync(IntPtr window, CancellationToken token)
    {
        if (Native.GetForegroundWindow() != window) return (null, null); // never send keys to another window
        var before = GetClipboardSequenceNumber();
        var snapshot = await Task.Run(ClipboardHelper.Capture, token);
        token.ThrowIfCancellationRequested();
        SendChord(VK_C);
        var watch = Stopwatch.StartNew();
        var resends = new Queue<long>(new long[] { 170, 340 });
        var after = before;
        while (watch.ElapsedMilliseconds < 560)
        {
            await Task.Delay(20, token);
            after = GetClipboardSequenceNumber();
            if (after != before) break;
            if (resends.Count > 0 && watch.ElapsedMilliseconds >= resends.Peek())
            {
                resends.Dequeue();
                if (Native.GetForegroundWindow() == window) SendChord(VK_C);
            }
        }
        if (after == before) return (null, null); // copy failed: never fall back to the old clipboard
        await Task.Delay(35, token); // let the source finish placing every format
        var (text, png, emptySelection) = await ReadClipboardAsync();
        var settled = GetClipboardSequenceNumber();
        if (snapshot != null) _ = ClipboardHelper.RestoreIfCurrentAsync(snapshot, settled);
        if (emptySelection) return (null, null);
        return (text, string.IsNullOrWhiteSpace(text) ? png : null);
    }

    private static Task<(string Text, byte[] Png, bool EmptySelection)> ReadClipboardAsync()
    {
        var done = new TaskCompletionSource<(string, byte[], bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            string text = null;
            byte[] png = null;
            var empty = false;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    var data = System.Windows.Forms.Clipboard.GetDataObject();
                    if (data == null) break;
                    // VS Code-family editors copy the whole line when nothing is selected.
                    if (data.GetDataPresent("vscode-editor-data"))
                    {
                        var raw = data.GetData("vscode-editor-data");
                        var json = raw as string ?? (raw is MemoryStream ms ? Encoding.UTF8.GetString(ms.ToArray()) : "");
                        empty = json.Contains("\"isFromEmptySelection\":true", StringComparison.Ordinal);
                    }
                    if (data.GetDataPresent(System.Windows.Forms.DataFormats.UnicodeText))
                        text = data.GetData(System.Windows.Forms.DataFormats.UnicodeText) as string;
                    if (string.IsNullOrWhiteSpace(text) && System.Windows.Forms.Clipboard.ContainsImage())
                    {
                        using var image = System.Windows.Forms.Clipboard.GetImage();
                        if (image != null)
                        {
                            using var stream = new MemoryStream();
                            image.Save(stream, ImageFormat.Png);
                            png = stream.ToArray();
                        }
                    }
                    break;
                }
                catch (ExternalException)
                {
                    Thread.Sleep(30 * (attempt + 1));
                }
                catch
                {
                    break;
                }
            }
            done.TrySetResult((text, png, empty));
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Explicit Insert: pastes text into the original window, then restores the clipboard if unchanged.</summary>
    public static async Task<bool> InsertAsync(IntPtr window, string text, CancellationToken token)
    {
        if (window == IntPtr.Zero || !IsWindow(window) || string.IsNullOrEmpty(text)) return false;
        var snapshot = await Task.Run(ClipboardHelper.Capture, token);
        if (!ClipboardHelper.SetText(text)) return false;
        var staged = GetClipboardSequenceNumber();
        if (Native.GetForegroundWindow() != window)
        {
            Native.SetForegroundWindow(window);
            await Task.Delay(140, token);
        }
        if (Native.GetForegroundWindow() != window)
        {
            if (snapshot != null) _ = ClipboardHelper.RestoreIfCurrentAsync(snapshot, staged);
            return false;
        }
        await WaitForModifiersReleasedAsync(token);
        SendChord(VK_V);
        await Task.Delay(400, token);
        if (snapshot != null) _ = ClipboardHelper.RestoreIfCurrentAsync(snapshot, staged);
        return true;
    }

    public static bool CopyToClipboard(string text) => !string.IsNullOrEmpty(text) && ClipboardHelper.SetText(text);

    // ------------------------------------------------------------------ keyboard

    private const byte VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_C = 0x43, VK_V = 0x56;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    /// <summary>The shortcut's own modifiers (e.g. Ctrl+Alt) must be up before we send Ctrl+C.</summary>
    private static async Task WaitForModifiersReleasedAsync(CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 1000)
        {
            if (!AnyDown(VK_MENU, VK_SHIFT, VK_LWIN, VK_RWIN, VK_CONTROL)) return;
            await Task.Delay(15, token);
        }
        foreach (var key in new[] { VK_MENU, VK_SHIFT, VK_LWIN, VK_RWIN, VK_CONTROL })
            if ((GetAsyncKeyState(key) & 0x8000) != 0) keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private static bool AnyDown(params byte[] keys) => keys.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0);

    private static void SendChord(byte key)
    {
        keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
}
