using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Luma.Core;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;

namespace Luma.Effects;

/// <summary>
/// Desktop haunting around the small pet: a click-through, non-activating window placed just
/// below Luma in z-order. Compact (max 3 ghosts, no reaper), throttled, and idle when nothing
/// is draining or restoring.
/// </summary>
public sealed class EffectsWindow : Window
{
    private readonly HauntSim _sim = new() { Home = false };
    private readonly HauntBack _back;
    private readonly HauntFront _front;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _last;
    private Func<Rect> _anchorPx;
    private Func<IntPtr> _petHandle;
    private double _scale = 1;

    public EffectsWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        IsHitTestVisible = false;
        Focusable = false;
        Title = "Luma effects";
        _back = new HauntBack(_sim);
        _front = new HauntFront(_sim);
        var grid = new Grid { IsHitTestVisible = false };
        grid.Children.Add(_back);
        grid.Children.Add(_front);
        Content = grid;
        SourceInitialized += (_, _) =>
        {
            Native.MakeOverlay(this, clickThrough: true, noActivate: true);
            _scale = Native.GetDpiForWindow(Native.Handle(this)) / 96.0;
        };
        DpiChanged += (_, e) => _scale = e.NewDpi.PixelsPerInchX / 96.0;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => Frame();
    }

    public void Attach(Func<Rect> anchorPx, Func<IntPtr> petHandle)
    {
        _anchorPx = anchorPx;
        _petHandle = petHandle;
    }

    public bool Enabled { get; set; } = true;
    private bool _petVisible = true; // false while Luma is tucked away (peeking) or hidden for fullscreen

    public void SetState(double energy, bool draining, bool restoring, int ghosts, bool reduced, bool study = false)
    {
        _sim.Energy = energy;
        _sim.Draining = Enabled && draining;
        _sim.Restoring = Enabled && restoring;
        _sim.DesiredGhosts = Math.Max(1, ghosts);
        _sim.Reduced = reduced;
        _sim.StudyGlow = Enabled && study;
        if (_sim.Active && !_timer.IsEnabled && Enabled && _petVisible)
        {
            if (!IsVisible) Show();
            _last = _clock.Elapsed.TotalMilliseconds;
            Follow();
            _timer.Start();
        }
    }

    public void SetPetVisible(bool visible)
    {
        _petVisible = visible;
        if (!visible) { _timer.Stop(); if (IsVisible) Hide(); }
        else if (_sim.Active && Enabled) SetState(_sim.Energy, _sim.Draining, _sim.Restoring, _sim.DesiredGhosts, _sim.Reduced, _sim.StudyGlow);
    }

    /// <summary>Keeps the effect area centred on Luma and just below it in z-order.</summary>
    public void Follow()
    {
        if (_anchorPx == null || !IsVisible) return;
        var a = _anchorPx();
        if (a.Width <= 0) return;
        var w = a.Width * 3.6;
        var h = a.Height * 2.7;
        var x = a.X + a.Width / 2 - w / 2;
        var y = a.Y + a.Height * 0.55 - h * 0.6;
        // Keep the whole effect area on Luma's monitor so ghosts near a screen edge aren't cut off.
        var area = System.Windows.Forms.Screen.FromRectangle(new System.Drawing.Rectangle((int)a.X, (int)a.Y, (int)Math.Max(1, a.Width), (int)Math.Max(1, a.Height))).WorkingArea;
        if (w <= area.Width) x = Math.Clamp(x, area.Left, area.Right - w);
        if (h <= area.Height) y = Math.Clamp(y, area.Top, area.Bottom - h);
        Width = w / _scale;
        Height = h / _scale;
        var pet = _petHandle?.Invoke() ?? IntPtr.Zero;
        Native.SetWindowPos(Native.Handle(this), pet != IntPtr.Zero ? pet : Native.HWND_TOPMOST, (int)x, (int)y, (int)w, (int)h, Native.SWP_NOACTIVATE);
        _sim.Bounds = new Size(w / _scale, h / _scale);
        _sim.Anchor = new Rect((a.X - x) / _scale, (a.Y - y) / _scale, a.Width / _scale, a.Height / _scale);
    }

    private void Frame()
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        var dt = now - _last;
        _last = now;
        Follow();
        _sim.Advance(dt);
        _back.InvalidateVisual();
        _front.InvalidateVisual();
        if (!_sim.Active)
        {
            _timer.Stop();
            _back.InvalidateVisual();
            _front.InvalidateVisual();
        }
    }
}
