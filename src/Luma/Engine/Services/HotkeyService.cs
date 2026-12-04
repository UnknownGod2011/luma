namespace KeyboardWtf.Services;

using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Interop;

// Luma: adapted from keyboard.wtf HotkeyService. The RegisterHotKey/parse/normalize logic is
// unchanged. Differences: messages arrive through WPF's ComponentDispatcher (Luma runs a WPF
// dispatcher loop, not a WinForms message filter), and Luma registers exactly two shortcuts
// (Talk, Ask) with ordered fallbacks and per-shortcut results for the settings UI.
public sealed class HotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;

    private readonly Dictionary<int, (string Name, string Hotkey, Action Handler)> _handlers = new();
    private int _nextId = 100;
    private bool _disposed;
    private bool _hooked;

    public event Action<string, string> RegistrationFailed;
    public event Action<string, string, string> RegistrationFallbackUsed;

    public IReadOnlyDictionary<string, string> ActiveRegistrations =>
        _handlers.Values.ToDictionary(entry => entry.Name, entry => entry.Hotkey, StringComparer.OrdinalIgnoreCase);

    public sealed record Registration(string Name, string Requested, string Active, string Error);

    /// <summary>Registers one named shortcut, trying the requested chord, then each fallback.</summary>
    public Registration Register(string name, string requested, Action handler, params string[] fallbacks)
    {
        EnsureHook();
        Unregister(name);
        if (TryRegister(name, requested, handler, out var primaryReason))
            return new(name, requested, requested, null);
        foreach (var fallback in fallbacks ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(fallback)
                || string.Equals(Normalize(requested), Normalize(fallback), StringComparison.OrdinalIgnoreCase)
                || ActiveRegistrations.Values.Any(v => string.Equals(Normalize(v), Normalize(fallback), StringComparison.OrdinalIgnoreCase)))
                continue;
            if (TryRegister(name, fallback, handler, out _))
            {
                RegistrationFallbackUsed?.Invoke(name, requested, fallback);
                AppLog.Warning($"{name} hotkey {requested} was unavailable; registered fallback {fallback}");
                return new(name, requested, fallback, primaryReason);
            }
        }
        RegistrationFailed?.Invoke(name, primaryReason);
        return new(name, requested, null, primaryReason);
    }

    public void Unregister(string name)
    {
        foreach (var pair in _handlers.Where(p => string.Equals(p.Value.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            UnregisterHotKey(IntPtr.Zero, pair.Key);
            _handlers.Remove(pair.Key);
        }
    }

    public static bool AreSame(string a, string b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private void EnsureHook()
    {
        if (_hooked) return;
        ComponentDispatcher.ThreadFilterMessage += OnThreadFilterMessage;
        _hooked = true;
    }

    private bool TryRegister(string name, string hotkey, Action handler, out string failureReason)
    {
        failureReason = "";
        if (!TryParse(hotkey, out var modifiers, out var key))
        {
            failureReason = $"Invalid shortcut: {hotkey}";
            return false;
        }

        var id = _nextId++;
        if (!RegisterHotKey(IntPtr.Zero, id, modifiers | ModNoRepeat, (uint)key))
        {
            failureReason = $"{hotkey} is already in use by Windows or another app.";
            return false;
        }

        _handlers[id] = (name, hotkey, handler);
        AppLog.Info($"Registered hotkey {name}: {hotkey}");
        return true;
    }

    private void OnThreadFilterMessage(ref MSG msg, ref bool handled)
    {
        if (handled || msg.message != WmHotkey) return;
        var id = msg.wParam.ToInt32();
        if (!_handlers.TryGetValue(id, out var entry)) return;
        handled = true;
        try { entry.Handler(); }
        catch (Exception ex) { AppLog.Error(ex, $"Hotkey handler failed: {entry.Name}"); }
    }

    private void UnregisterAll()
    {
        foreach (var id in _handlers.Keys.ToArray())
            UnregisterHotKey(IntPtr.Zero, id);
        _handlers.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hooked)
        {
            ComponentDispatcher.ThreadFilterMessage -= OnThreadFilterMessage;
            _hooked = false;
        }
        UnregisterAll();
    }

    internal static string Normalize(string hotkey) =>
        string.Join("+", (hotkey ?? string.Empty).Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Equals("Control", StringComparison.OrdinalIgnoreCase) ? "Ctrl" : p)
            .Select(p => p.ToUpperInvariant()));

    internal static bool TryParse(string hotkey, out uint modifiers, out Keys key)
    {
        modifiers = 0;
        key = Keys.None;

        foreach (var raw in (hotkey ?? string.Empty).Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || raw.Equals("Control", StringComparison.OrdinalIgnoreCase))
                modifiers |= ModControl;
            else if (raw.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                modifiers |= ModAlt;
            else if (raw.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                modifiers |= ModShift;
            else if (raw.Equals("Win", StringComparison.OrdinalIgnoreCase) || raw.Equals("Windows", StringComparison.OrdinalIgnoreCase))
                modifiers |= ModWin;
            else if (raw == ",")
                key = Keys.Oemcomma;
            else if (raw.Equals("Space", StringComparison.OrdinalIgnoreCase))
                key = Keys.Space;
            else if (Enum.TryParse<Keys>(raw, true, out var parsed))
                key = parsed;
        }

        // Luma: a global shortcut needs at least one modifier so plain typing is never captured.
        return key != Keys.None && modifiers != 0;
    }

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
