using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Luma.Core;
using Luma.Effects;
using Luma.Pet;
using Luma.UI;
using Color = System.Windows.Media.Color;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Luma.Home;

/// <summary>
/// The large, live Luma on Home and in onboarding: the same original atlas and motion engine as
/// the desktop pet, draggable inside the stage, following the cursor, with the full haunting
/// (ghosts, reaper, soul threads, restoration light) driven by the real energy value.
/// </summary>
public sealed class HomeStage : Grid
{
    private readonly HauntSim _sim = new() { Home = true };
    private readonly HauntBack _back;
    private readonly HauntFront _front;
    private readonly Border _backdrop = new();
    private readonly Canvas _canvas = new();
    private readonly LumaSprite _sprite = new();
    private readonly LumaMotion _motion = new();
    private readonly Border _bubble;
    private readonly TextBlock _bubbleText = new() { FontFamily = Theme.Text, FontSize = 14.5, TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Random _random = new();
    private double _last;
    private bool _rendering;
    private bool _composeScene;
    private Point _pos = new(double.NaN, double.NaN);
    private bool _pressed, _dragging;
    private Point _pressAt, _grab;
    private double _lastClick = -1000, _lastDragX;
    private double _nextIdle = 5000;
    private (Point From, Point To, double Start, double Duration)? _walk;
    private double _colourLevel = 1;
    private bool _hadEffects;

    public HomeStage(double spriteWidth = 210)
    {
        ClipToBounds = true;
        _back = new HauntBack(_sim);
        _front = new HauntFront(_sim);
        _bubble = new Border
        {
            Child = _bubbleText,
            Background = Theme.Glass,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 11, 16, 12),
            MaxWidth = 330,
            Visibility = Visibility.Collapsed,
            Effect = Theme.SoftShadow(20, 0.3),
            IsHitTestVisible = false,
        };
        _bubbleText.Foreground = Theme.Ink;
        Children.Add(_backdrop);
        Children.Add(_back);
        Children.Add(_canvas);
        Children.Add(_front);
        _canvas.Children.Add(_sprite);
        _canvas.Children.Add(_bubble);
        SpriteWidth = spriteWidth;
        _sprite.Cursor = System.Windows.Input.Cursors.Hand;
        System.Windows.Automation.AutomationProperties.SetName(_sprite, "Luma, crystal companion. Drag to move, click to hop.");
        _sprite.MouseLeftButtonDown += Down;
        _sprite.MouseMove += Move;
        _sprite.MouseLeftButtonUp += Up;
        _sprite.LostMouseCapture += (_, _) => { _pressed = false; _dragging = false; _motion.Walking = 0; };
        Loaded += (_, _) => StartRendering();
        Unloaded += (_, _) => StopRendering();
        IsVisibleChanged += (_, _) => { if (IsVisible) StartRendering(); else StopRendering(); };
        SizeChanged += (_, _) =>
        {
            Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), 22, 22);
            if (double.IsNaN(_pos.X)) Home(); else _pos = ClampPos(_pos);
            UpdateBackdrop();
        };
        UpdateBackdrop();
    }

    public double SpriteWidth
    {
        get => _sprite.SpriteWidth;
        set
        {
            _sprite.SpriteWidth = value;
            var h = value * LumaAtlas.CellH / LumaAtlas.CellW;
            _sprite.Width = value * 1.6;
            _sprite.Height = h * 1.3;
            _sprite.BottomInset = h * 0.1;
            if (!double.IsNaN(_pos.X)) _pos = ClampPos(_pos);
        }
    }

    public LumaMotion Motion => _motion;
    public double Energy => _motion.Energy;

    public void SetFocus(double energy, bool draining, bool restoring, bool studying, int ghosts, bool reduced, bool effects)
    {
        if (effects && draining && !_sim.Draining && !_pressed)
        {
            _composeScene = true;
            _walk = null;
            _motion.Walking = 0;
        }
        if (!draining) _composeScene = false;
        _motion.Energy = energy;
        _motion.Draining = draining;
        _motion.Studying = studying;
        _motion.Reduced = reduced;
        _sim.Energy = energy;
        _sim.Draining = effects && draining;
        _sim.Restoring = effects && restoring;
        _sim.DesiredGhosts = Math.Max(1, ghosts);
        _sim.Reduced = reduced;
        _sim.StudyGlow = effects && studying; // callers pass "Study running" (not paused)
        _colourLevel = effects ? Math.Clamp(energy / 100, 0, 1) : 1;
        UpdateBackdrop();
    }

    public void Play(PetAction action) => _motion.Play(action);

    public void SetActivity(PetState state) => _motion.State = state;

    public void Say(string text)
    {
        _bubbleText.Text = text ?? "";
        if (string.IsNullOrWhiteSpace(text)) { _bubble.Visibility = Visibility.Collapsed; return; }
        _bubble.Visibility = Visibility.Visible;
        _bubble.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
    }

    /// <summary>Places Luma at a relative spot in the stage (0..1).</summary>
    public void PlaceAt(double rx, double ry)
    {
        if (ActualWidth <= 0) { Loaded += (_, _) => PlaceAt(rx, ry); return; }
        _pos = ClampPos(new Point(ActualWidth * rx - _sprite.Width / 2, ActualHeight * ry - _sprite.Height / 2));
    }

    private void Home() => _pos = ClampPos(new Point((ActualWidth - _sprite.Width) / 2, ActualHeight * 0.58 - _sprite.Height / 2));

    private Point ClampPos(Point p)
    {
        if (ActualWidth <= 0) return p;
        var r = _sprite.SpriteRect;
        var minX = -r.X + 8;
        var maxX = ActualWidth - r.Right - 8;
        var minY = -r.Y + 8;
        var maxY = ActualHeight - r.Bottom - 8;
        return new Point(Math.Clamp(p.X, minX, Math.Max(minX, maxX)), Math.Clamp(p.Y, minY, Math.Max(minY, maxY)));
    }

    private void StartRendering()
    {
        if (_rendering || !IsVisible) return;
        _rendering = true;
        _last = _clock.Elapsed.TotalMilliseconds;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object sender, EventArgs e)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        var dt = Math.Min(50, now - _last);
        if (dt < 14) return; // ~60 fps cap even on high-refresh displays
        _last = now;
        if (double.IsNaN(_pos.X)) Home();

        var cursor = Native.CursorPx();
        try
        {
            var local = _canvas.PointFromScreen(cursor);
            var r = _sprite.SpriteRect;
            _motion.LookAt(local.X - (_pos.X + r.X + r.Width / 2), local.Y - (_pos.Y + r.Y + r.Height / 2));
        }
        catch (InvalidOperationException) { }

        if (_motion.Energy <= 0 && !_dragging) { _walk = null; _motion.Walking = 0; }
        if (_composeScene && !_pressed)
        {
            var centre = ClampPos(new Point((ActualWidth - _sprite.Width) / 2, ActualHeight * .61 - _sprite.Height / 2));
            _pos += (centre - _pos) * (_motion.Reduced ? 1 : 1 - Math.Exp(-dt / 360));
            if ((_pos - centre).Length < .5) { _pos = centre; _composeScene = false; }
        }
        AdvanceWalk(now);
        Idle(now);
        _motion.Advance(dt);
        Canvas.SetLeft(_sprite, _pos.X);
        Canvas.SetTop(_sprite, _pos.Y);
        var rect = _sprite.SpriteRect;
        var anchor = new Rect(_pos.X + rect.X, _pos.Y + rect.Y, rect.Width, rect.Height);
        _sprite.Update(_motion.Pose(), _colourLevel, now);
        if (_bubble.Visibility == Visibility.Visible)
        {
            _bubble.Measure(new Size(330, double.PositiveInfinity));
            var bw = _bubble.DesiredSize.Width;
            var bh = _bubble.DesiredSize.Height;
            var bx = Math.Clamp(anchor.X + anchor.Width / 2 - bw / 2, 10, Math.Max(10, ActualWidth - bw - 10));
            var by = anchor.Y - bh - 4;
            if (by < 10) by = anchor.Bottom + 6;
            Canvas.SetLeft(_bubble, bx);
            Canvas.SetTop(_bubble, by);
        }

        _sim.Bounds = new Size(ActualWidth, ActualHeight);
        _sim.Anchor = anchor;
        if (_sim.Active || _hadEffects)
        {
            _sim.LeftSource = _sprite.ExtractionPoint(-1) + (Vector)_pos;
            _sim.RightSource = _sprite.ExtractionPoint(1) + (Vector)_pos;
            _sim.Advance(dt);
            _back.InvalidateVisual();
            _front.InvalidateVisual();
            _hadEffects = _sim.Active;
        }
    }

    private void Idle(double now)
    {
        if (_motion.Draining || _motion.Studying || _motion.Energy <= 0 || _pressed || _walk != null || _motion.ActionActive || _motion.State != PetState.Idle) return;
        if (now < _nextIdle) return;
        _nextIdle = now + 7000 + _random.NextDouble() * 9000;
        if (_motion.Energy < 15 || _motion.Reduced) { if (!_motion.Reduced) _motion.Play(PetAction.HeadTilt); return; }
        var roll = _random.NextDouble();
        if (roll < 0.4 && ActualWidth > 0)
        {
            var dx = (60 + _random.NextDouble() * 160) * (_random.NextDouble() < 0.5 ? -1 : 1);
            var to = ClampPos(new Point(_pos.X + dx, _pos.Y + (_random.NextDouble() - 0.5) * 40));
            var distance = (to - _pos).Length;
            if (distance > 20) _walk = (_pos, to, now, Math.Max(900, distance / (75 * _motion.SpeedFactor) * 1000));
        }
        else
        {
            var actions = new[] { PetAction.Wave, PetAction.Jump, PetAction.Shimmer, PetAction.HeadTilt, PetAction.Stretch };
            _motion.Play(actions[_random.Next(actions.Length)]);
        }
    }

    private void AdvanceWalk(double now)
    {
        if (_walk is not { } w || _dragging) return;
        var t = Math.Clamp((now - w.Start) / w.Duration, 0, 1);
        var e = t * t * (3 - 2 * t);
        _motion.Walking = w.To.X >= w.From.X ? 1 : -1;
        _pos = new Point(w.From.X + (w.To.X - w.From.X) * e, w.From.Y + (w.To.Y - w.From.Y) * e);
        if (t >= 1) { _walk = null; _motion.Walking = 0; }
    }

    private void Down(object sender, MouseButtonEventArgs e)
    {
        if (!_sprite.CaptureMouse()) return;
        _composeScene = false;
        _pressed = true;
        _dragging = false;
        _walk = null;
        _motion.Walking = 0;
        _pressAt = e.GetPosition(_canvas);
        _grab = new Point(_pressAt.X - _pos.X, _pressAt.Y - _pos.Y);
        _lastDragX = _pressAt.X;
        e.Handled = true;
    }

    private void Move(object sender, MouseEventArgs e)
    {
        if (!_pressed || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(_canvas);
        if (!_dragging && Math.Abs(p.X - _pressAt.X) < 4 && Math.Abs(p.Y - _pressAt.Y) < 4) return;
        _dragging = true;
        if (Math.Abs(p.X - _lastDragX) > 0.6) _motion.Walking = p.X > _lastDragX ? 1 : -1;
        _lastDragX = p.X;
        _pos = ClampPos(new Point(p.X - _grab.X, p.Y - _grab.Y));
        e.Handled = true;
    }

    private void Up(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        var dragged = _dragging;
        _pressed = false;
        _dragging = false;
        _motion.Walking = 0;
        _sprite.ReleaseMouseCapture();
        if (!dragged)
        {
            var now = _clock.Elapsed.TotalMilliseconds;
            _motion.Play(now - _lastClick < 380 ? PetAction.Wave : PetAction.Jump);
            _lastClick = now;
            Clicked?.Invoke();
        }
        else Dragged?.Invoke();
        _nextIdle = _clock.Elapsed.TotalMilliseconds + 6000;
        e.Handled = true;
    }

    public event Action Clicked;
    public event Action Dragged;

    private void UpdateBackdrop()
    {
        var e = Math.Clamp(_motion.Energy / 100, 0, 1);
        Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        var light = Theme.Light;
        var top = light ? Mix(Color.FromRgb(0xD8, 0xDA, 0xE0), Color.FromRgb(0xDF, 0xF2, 0xFF), e) : Mix(Color.FromRgb(0x17, 0x14, 0x1D), Color.FromRgb(0x12, 0x24, 0x3C), e);
        var bottom = light ? Mix(Color.FromRgb(0xC9, 0xCB, 0xD2), Color.FromRgb(0xF4, 0xF8, 0xFC), e) : Mix(Color.FromRgb(0x08, 0x07, 0x0B), Color.FromRgb(0x0A, 0x10, 0x1A), e);
        var brush = new LinearGradientBrush(top, bottom, 90);
        brush.Freeze();
        _backdrop.Background = brush;
        _backdrop.CornerRadius = new CornerRadius(22);
        _backdrop.BorderBrush = Theme.Line;
        _backdrop.BorderThickness = new Thickness(1);
    }
}
