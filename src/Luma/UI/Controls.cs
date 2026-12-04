using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyboardWtf.Services;
using NAudio.Wave;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Luma.UI;

/// <summary>Click, then press a chord. Requires at least one modifier; Esc cancels.</summary>
public sealed class ShortcutButton : ContentControl
{
    private readonly Button _button;
    private string _value;
    private bool _capturing;

    public ShortcutButton(string value)
    {
        _value = value;
        _button = Theme.TextButton(Display(value), height: 34);
        _button.MinWidth = 150;
        _button.Click += (_, _) => BeginCapture();
        _button.PreviewKeyDown += OnKey;
        _button.LostKeyboardFocus += (_, _) => { if (_capturing) EndCapture(null); };
        Content = _button;
        System.Windows.Automation.AutomationProperties.SetName(_button, "Change shortcut, currently " + value);
    }

    /// <summary>Return false to refuse capture (e.g. while a conversation is running).</summary>
    public Func<bool> Starting { get; set; }
    public Action Ending { get; set; }
    public event Action<string> Captured;

    private void BeginCapture()
    {
        if (_capturing) return;
        if (Starting != null && !Starting()) return;
        _capturing = true;
        SetLabel("Press the new shortcut…");
        _button.Focus();
    }

    private void EndCapture(string chord)
    {
        _capturing = false;
        if (chord != null) _value = chord;
        SetLabel(Display(_value));
        Ending?.Invoke();
        if (chord != null) Captured?.Invoke(chord);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!_capturing) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { EndCapture(null); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None || mods == ModifierKeys.Shift) { SetLabel("Add Ctrl, Alt or Win…"); return; }
        var name = ((System.Windows.Forms.Keys)KeyInterop.VirtualKeyFromKey(key)).ToString();
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(name);
        var chord = string.Join("+", parts);
        if (!HotkeyService.TryParse(chord, out _, out _)) { SetLabel("That key can't be used"); return; }
        EndCapture(chord);
    }

    private void SetLabel(string text)
    {
        if (_button.Content is StackPanel stack && stack.Children.OfType<TextBlock>().LastOrDefault() is { } label) label.Text = text;
    }

    public static string Display(string chord) => string.IsNullOrWhiteSpace(chord) ? "Not set" : chord.Replace("+", " + ");
}

/// <summary>Live microphone level for the explicit "Test microphone" control only.</summary>
public sealed class MicMeter : IDisposable
{
    private WaveInEvent _wave;

    public event Action<double> Level;

    public bool Running => _wave != null;

    public bool Start(int device)
    {
        Stop();
        try
        {
            _wave = new WaveInEvent { DeviceNumber = Math.Max(0, device), WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 60 };
            _wave.DataAvailable += (_, e) =>
            {
                var peak = 0;
                for (var i = 0; i + 1 < e.BytesRecorded; i += 2)
                {
                    var sample = Math.Abs((short)(e.Buffer[i] | (e.Buffer[i + 1] << 8)));
                    if (sample > peak) peak = sample;
                }
                var db = peak > 0 ? 20 * Math.Log10(peak / 32768.0) : -96;
                Level?.Invoke(Math.Clamp((db + 60) / 60, 0, 1));
            };
            _wave.StartRecording();
            return true;
        }
        catch
        {
            Stop();
            return false;
        }
    }

    public void Stop()
    {
        if (_wave == null) return;
        try { _wave.StopRecording(); } catch { }
        try { _wave.Dispose(); } catch { }
        _wave = null;
    }

    public void Dispose() => Stop();

    public static IReadOnlyList<(int Id, string Name)> Microphones()
    {
        var list = new List<(int, string)> { (-1, "Windows default") };
        try
        {
            for (var i = 0; i < WaveInEvent.DeviceCount; i++) list.Add((i, WaveInEvent.GetCapabilities(i).ProductName));
        }
        catch { }
        return list;
    }

    public static IReadOnlyList<(int Id, string Name)> Speakers()
    {
        var list = new List<(int, string)> { (-1, "Windows default") };
        try
        {
            for (var i = 0; i < WaveOut.DeviceCount; i++) list.Add((i, WaveOut.GetCapabilities(i).ProductName));
        }
        catch { }
        return list;
    }
}

/// <summary>Short explicit recording (custom Ask instruction by voice). Stops on silence or 10 s.</summary>
public static class QuickRecorder
{
    public static async Task<byte[]> RecordAsync(int device, CancellationToken token)
    {
        using var stream = new MemoryStream();
        var format = new WaveFormat(16000, 16, 1);
        using var wave = new WaveInEvent { DeviceNumber = Math.Max(0, device), WaveFormat = format, BufferMilliseconds = 80 };
        var writer = new WaveFileWriter(new IgnoreDisposeStream(stream), format);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var heard = false;
        var silentMs = 0.0;
        var totalMs = 0.0;
        wave.DataAvailable += (_, e) =>
        {
            writer.Write(e.Buffer, 0, e.BytesRecorded);
            var peak = 0;
            for (var i = 0; i + 1 < e.BytesRecorded; i += 2) peak = Math.Max(peak, Math.Abs((short)(e.Buffer[i] | (e.Buffer[i + 1] << 8))));
            var ms = e.BytesRecorded / 32.0;
            totalMs += ms;
            if (peak > 2200) { heard = true; silentMs = 0; } else silentMs += ms;
            if ((heard && silentMs > 1100) || totalMs > 10000) done.TrySetResult(true);
        };
        wave.RecordingStopped += (_, _) => done.TrySetResult(true);
        wave.StartRecording();
        using (token.Register(() => done.TrySetCanceled()))
        {
            try { await done.Task; }
            finally { try { wave.StopRecording(); } catch { } }
        }
        writer.Flush();
        writer.Dispose();
        return heard ? stream.ToArray() : null;
    }

    private sealed class IgnoreDisposeStream : Stream
    {
        private readonly Stream _inner;
        public IgnoreDisposeStream(Stream inner) => _inner = inner;
        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing) { }
    }
}
