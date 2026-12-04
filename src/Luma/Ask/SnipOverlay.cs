using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Luma.Core;
using Luma.UI;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Luma.Ask;

/// <summary>
/// Deliberate region selection. One overlay per monitor (correct per-monitor DPI); returns the
/// selected rectangle in physical pixels, or null when cancelled (Esc, click outside, focus lost).
/// Nothing is captured until a region is chosen; cancelling performs no action.
/// </summary>
public sealed class SnipOverlay : Window
{
    private readonly Native.MonitorArea _monitor;
    private readonly Action<Int32Rect?> _finish;
    private readonly Canvas _canvas = new();
    private readonly Path _dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0x70, 0x05, 0x08, 0x10)), IsHitTestVisible = false };
    private readonly Rectangle _frame = new() { Stroke = Theme.Accent, StrokeThickness = 1.5, Visibility = Visibility.Collapsed, IsHitTestVisible = false, RadiusX = 3, RadiusY = 3 };
    private readonly Border _hint;
    private Point? _start;

    private SnipOverlay(Native.MonitorArea monitor, Action<Int32Rect?> finish)
    {
        _monitor = monitor;
        _finish = finish;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0)); // receives mouse everywhere
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Cursor = System.Windows.Input.Cursors.Cross;
        Title = "Luma snip";

        _hint = new Border
        {
            Background = Theme.Glass,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 9, 16, 10),
            Child = Theme.Label("Drag to snip a region for Luma  ·  Esc cancels", 13.5, Theme.Ink, FontWeights.SemiBold, wrap: false),
            IsHitTestVisible = false,
        };
        _canvas.Children.Add(_dim);
        _canvas.Children.Add(_frame);
        _canvas.Children.Add(_hint);
        Content = _canvas;

        SourceInitialized += (_, _) =>
        {
            var b = _monitor.Bounds;
            Native.SetWindowPos(Native.Handle(this), Native.HWND_TOPMOST, b.Left, b.Top, b.Width, b.Height, Native.SWP_SHOWWINDOW);
        };
        Loaded += (_, _) => Layout(null);
        SizeChanged += (_, _) => Layout(CurrentRect());
        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        MouseRightButtonUp += (_, _) => _finish(null);
        KeyDown += OnKey;
        Deactivated += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            var fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && Native.WindowProcessId(fg) != Environment.ProcessId) _finish(null);
        });
    }

    /// <summary>Shows overlays on every monitor and resolves with the chosen physical-pixel region.</summary>
    public static Task<Int32Rect?> SelectAsync(CancellationToken token)
    {
        var tcs = new TaskCompletionSource<Int32Rect?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlays = new List<SnipOverlay>();
        void Finish(Int32Rect? result)
        {
            if (!tcs.TrySetResult(result)) return;
            foreach (var o in overlays) { try { o.Close(); } catch { } }
        }
        foreach (var monitor in Native.AllMonitors())
        {
            var overlay = new SnipOverlay(monitor, Finish);
            overlays.Add(overlay);
            overlay.Show();
        }
        var cursor = Native.CursorPx();
        var active = overlays.FirstOrDefault(o => o._monitor.Bounds.Left <= cursor.X && cursor.X < o._monitor.Bounds.Right
            && o._monitor.Bounds.Top <= cursor.Y && cursor.Y < o._monitor.Bounds.Bottom) ?? overlays.FirstOrDefault();
        active?.Activate();
        active?.Focus();
        var registration = token.Register(() => System.Windows.Application.Current.Dispatcher.BeginInvoke(() => Finish(null)));
        _ = tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        return tcs.Task;
    }

    private Rect? CurrentRect()
    {
        if (_start is not { } s || _frame.Visibility != Visibility.Visible) return null;
        return new Rect(Canvas.GetLeft(_frame), Canvas.GetTop(_frame), _frame.Width, _frame.Height);
    }

    private void Layout(Rect? selection)
    {
        var full = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight));
        _dim.Data = selection is { } r && r.Width > 0 && r.Height > 0
            ? Geometry.Combine(full, new RectangleGeometry(r, 3, 3), GeometryCombineMode.Exclude, null)
            : full;
        _hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_hint, (ActualWidth - _hint.DesiredSize.Width) / 2);
        Canvas.SetTop(_hint, 28);
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(this);
        _frame.Visibility = Visibility.Visible;
        Canvas.SetLeft(_frame, _start.Value.X);
        Canvas.SetTop(_frame, _start.Value.Y);
        _frame.Width = _frame.Height = 0;
        _hint.Visibility = Visibility.Collapsed;
        CaptureMouse();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_start is not { } s || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        var r = new Rect(s, p);
        Canvas.SetLeft(_frame, r.X);
        Canvas.SetTop(_frame, r.Y);
        _frame.Width = r.Width;
        _frame.Height = r.Height;
        Layout(r);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_start is not { } s) return;
        ReleaseMouseCapture();
        var end = e.GetPosition(this);
        _start = null;
        var a = PointToScreen(s);
        var b = PointToScreen(end);
        var left = (int)Math.Floor(Math.Min(a.X, b.X));
        var top = (int)Math.Floor(Math.Min(a.Y, b.Y));
        var right = (int)Math.Ceiling(Math.Max(a.X, b.X));
        var bottom = (int)Math.Ceiling(Math.Max(a.Y, b.Y));
        if (right - left < 8 || bottom - top < 8)
        {
            _frame.Visibility = Visibility.Collapsed;
            _hint.Visibility = Visibility.Visible;
            Layout(null);
            return; // a click is not a snip
        }
        _finish(new Int32Rect(left, top, right - left, bottom - top));
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { _finish(null); e.Handled = true; }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    /// <summary>Captures exactly the chosen physical-pixel region as PNG (downscaled if huge).</summary>
    public static byte[] CaptureRegion(Int32Rect region)
    {
        DwmFlush();
        using var bitmap = new System.Drawing.Bitmap(region.Width, region.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
            g.CopyFromScreen(region.X, region.Y, 0, 0, new System.Drawing.Size(region.Width, region.Height));
        var max = Math.Max(region.Width, region.Height);
        System.Drawing.Bitmap output = bitmap;
        if (max > 2000)
        {
            var scale = 2000.0 / max;
            output = new System.Drawing.Bitmap(bitmap, new System.Drawing.Size((int)(region.Width * scale), (int)(region.Height * scale)));
        }
        try
        {
            using var stream = new MemoryStream();
            output.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
        finally
        {
            if (!ReferenceEquals(output, bitmap)) output.Dispose();
        }
    }
}
