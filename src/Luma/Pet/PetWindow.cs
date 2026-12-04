using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Luma.Core;
using Luma.UI;
using Button = System.Windows.Controls.Button;
using Point = System.Windows.Point;

namespace Luma.Pet;

public enum VoiceIndicator { Off, Connecting, Listening, Speaking, Thinking }

/// <summary>
/// The living desktop pet. Transparent, topmost, never activated by animation; transparent
/// pixels pass clicks through (layered window). Behaviour priority: drag/capture/controls >
/// voice/ask/task feedback > energy mood > idle wandering.
///
/// Geometry: movement limits use the crystal's opaque pixels (measured from the original atlas),
/// not the transparent cell or the window, so the visible crystal reaches every edge of the work
/// area. The control row has no reserved space: it is placed below Luma, or above it when Luma
/// stands at the bottom edge, and is collapsed (not hit-testable) whenever it is hidden.
/// "Hide Luma" tucks the crystal behind a side edge with a small part peeking out (a distinct
/// placement state that normal clamping never pulls back onscreen).
/// </summary>
public sealed class PetWindow : Window
{
    // Opaque bounds of the idle/walk/jump rows of the 192x208 cells (scripts: atlas measurement).
    private const double OpaqueLeft = 17 / 192.0, OpaqueRight = 175 / 192.0, OpaqueTop = 6 / 208.0, OpaqueBottom = 202 / 208.0;
    private const double PeekVisibleFraction = 0.38; // share of the crystal's width left showing
    private const double PeekMinVisibleDip = 22;     // ...but never less than this, so a tiny Luma stays grabbable
    private const double HideDelayMs = 450;

    private readonly SettingsStore _store;
    private readonly LumaMotion _motion = new();
    private readonly LumaSprite _sprite = new();
    private readonly Canvas _root = new();
    private readonly Border _controlsCard;
    private readonly StackPanel _controls = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private Button _mic, _ask, _speaker, _settings;
    private readonly DispatcherTimer _tick;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Random _random = new();
    private double _lastTickMs;
    private double _x, _y; // window top-left, physical px
    private double _scale = 1;
    private bool _placed;

    // Layout (DIPs), recomputed by ApplySize.
    private double _w, _h, _headroom, _slot, _button, _cardW, _cardH;
    private bool _controlsAbove;

    // Interaction state
    private bool _pressed, _dragging;
    private Point _pressCursor, _pressWindow;
    private double _lastDragX;
    private double _outsideSinceMs = -1;
    private bool _controlsShown;
    private bool _keyboardControls;
    private double _lastInteractionMs;
    private double _lastClickMs = -1000;

    // Behaviour state
    private (double FromX, double FromY, double ToX, double ToY, double Start, double Duration, bool Run)? _walk;
    private double _nextAmbientMs = 12000;
    private double _nextDanceMs;
    private double _lastFullscreenCheck;
    private bool _hiddenForFullscreen;
    private PetState _activity = PetState.Idle;
    private VoiceIndicator _voice = VoiceIndicator.Off;
    private bool _muted, _askBusy;
    private double _colourLevel = 1;
    private Point? _flyTarget;

    public PetWindow(SettingsStore store)
    {
        _store = store;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Manual;
        Title = "Luma";
        FontFamily = Theme.Text;
        UseLayoutRounding = true;

        // No pill, no borders: just the icons, sized to Luma. The row is collapsed whenever hidden.
        _controlsCard = new Border
        {
            Child = _controls,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Visibility = Visibility.Collapsed,
            Opacity = 0,
        };
        System.Windows.Automation.AutomationProperties.SetName(_controlsCard, "Luma controls");

        _root.Children.Add(_sprite);
        _root.Children.Add(_controlsCard);
        Content = _root;

        _sprite.Cursor = Cursors.Hand;
        _sprite.MouseLeftButtonDown += SpriteDown;
        _sprite.MouseMove += SpriteMove;
        _sprite.MouseLeftButtonUp += SpriteUp;
        _sprite.LostMouseCapture += (_, _) => EndPress(cancelled: true);
        _sprite.MouseRightButtonUp += (_, e) => { NoteInteraction(); ContextMenuRequested?.Invoke(); e.Handled = true; };
        System.Windows.Automation.AutomationProperties.SetName(_sprite, "Luma, crystal companion");
        PreviewKeyDown += OnKey;

        ApplySize();
        SourceInitialized += (_, _) =>
        {
            Native.MakeOverlay(this, clickThrough: false, noActivate: true);
            _scale = Native.GetDpiForWindow(Native.Handle(this)) / 96.0;
        };
        DpiChanged += (_, e) =>
        {
            var center = SpriteCenterPx;
            _scale = e.NewDpi.PixelsPerInchX / 96.0;
            Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                if (Peeking) PlacePeek(persist: false); else PlaceSpriteCenter(center, persist: false);
            });
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;

        _tick = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _tick.Tick += (_, _) => Tick();
        _nextDanceMs = (8 + _random.NextDouble() * 7) * 60000; // luma README: dances wait 8–15 minutes
    }

    public event Action TalkRequested;
    public event Action AskRequested;
    public event Action MuteToggled;
    public event Action QuickSettingsRequested;
    public event Action ContextMenuRequested;
    public event Action Moved;
    public event Action<bool> HoverChanged;
    /// <summary>Raised when the user drags a peeking Luma back onto the desktop.</summary>
    public event Action PeekEndedByDrag;

    public LumaMotion Motion => _motion;
    public double SpriteWidth => _store.Current.Pet.Width;
    public bool Peeking => _store.Current.Pet.Peeking;

    /// <summary>Extra region (physical px) that keeps the controls open, e.g. the quick-settings popover.</summary>
    public Func<Rect?> HoverExtension { get; set; }

    /// <summary>The sprite cell inside the window, in DIPs (independent of WPF layout passes).</summary>
    private Rect SpriteLocal => new((Width - _w) / 2, _slot + _headroom, _w, _h);

    /// <summary>Sprite cell bounds in physical screen pixels (no dance/jump offsets).</summary>
    public Rect SpriteRectPx
    {
        get
        {
            var r = SpriteLocal;
            return new Rect(_x + r.X * _scale, _y + r.Y * _scale, r.Width * _scale, r.Height * _scale);
        }
    }

    /// <summary>The crystal's opaque pixels in physical screen pixels: what the user actually sees.</summary>
    public Rect VisibleRectPx => Visible(SpriteRectPx);

    /// <summary>Luma plus its control row while shown: the anchor that bubbles and popovers avoid.</summary>
    public Rect AnchorRectPx
    {
        get
        {
            var r = VisibleRectPx;
            if (_controlsShown) r.Union(CardRectPx);
            return r;
        }
    }

    private Rect CardRectPx => new(_x + Canvas.GetLeft(_controlsCard) * _scale, _y + Canvas.GetTop(_controlsCard) * _scale, _cardW * _scale, _cardH * _scale);

    public Point SpriteCenterPx { get { var r = SpriteRectPx; return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); } }
    public double DpiScale => _scale;
    public bool IsShownOnDesktop => IsVisible && !_hiddenForFullscreen;
    public bool ControlsShown => _controlsShown;

    private static Rect Visible(Rect sprite) => sprite.Width <= 0 ? sprite : new Rect(
        sprite.X + sprite.Width * OpaqueLeft, sprite.Y + sprite.Height * OpaqueTop,
        sprite.Width * (OpaqueRight - OpaqueLeft), sprite.Height * (OpaqueBottom - OpaqueTop));

    public void Start()
    {
        Show();
        if (!_placed) RestorePlacement();
        _tick.Start();
    }

    /// <summary>Applies the stored size: crystal, window, hit areas, control row and placement.</summary>
    public void ApplySize()
    {
        Point? keepFeet = null;
        if (_placed) { var v = VisibleRectPx; keepFeet = new Point(v.X + v.Width / 2, v.Bottom); }
        _w = _store.Current.Pet.Width;
        _h = _w * LumaAtlas.CellH / LumaAtlas.CellW;
        // Icons scale with Luma: tiny Luma, tiny icons (the row stays about as wide as the crystal).
        _button = Math.Clamp(Math.Round(_w * 0.27), 16, 30);
        var margin = Math.Max(1, Math.Round(_button * 0.1));
        BuildControls(margin);
        _controlsCard.Padding = new Thickness(0);
        _cardW = 4 * (_button + margin * 2);
        _cardH = _button;
        _controlsCard.Width = _cardW;
        _controlsCard.Height = _cardH;

        _headroom = Math.Round(_h * 0.30) + 4; // jumps and dances rise above the crystal
        _slot = _cardH + 6;
        // Wide enough that the icon row can shift inward at a screen edge (transparent pixels click through).
        var width = Math.Ceiling(Math.Max(_w * 1.9, _cardW * 2 + 8));
        var height = Math.Ceiling(_slot + _headroom + _h + _slot);
        Width = width;
        Height = height;
        _root.Width = width;
        _root.Height = height;
        _sprite.SpriteWidth = _w;
        _sprite.BottomInset = 0;
        _sprite.Width = width;
        _sprite.Height = _headroom + _h;
        Canvas.SetLeft(_sprite, 0);
        Canvas.SetTop(_sprite, _slot);
        PositionCard();
        _motion.Reduced = _store.Current.Pet.ReducedMotion;
        if (_placed)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                if (Peeking) PlacePeek(persist: false);
                else if (keepFeet is { } feet) PlaceVisibleBottomCenter(feet, persist: true);
            });
        }
    }

    private void BuildControls(double margin)
    {
        _controls.Children.Clear();
        _mic = IconButton(IconGlyph(Theme.GlyphMic), "Talk to Luma");
        _ask = IconButton(CursorGlyph(), "Ask Luma about your selection or a snip");
        _speaker = IconButton(IconGlyph(Theme.GlyphSpeaker), "Mute Luma's voice");
        _settings = IconButton(IconGlyph(Theme.GlyphSettings), "Quick settings");
        foreach (var b in new[] { _mic, _ask, _speaker, _settings })
        {
            b.Margin = new Thickness(margin, 0, margin, 0);
            // Not focusable and firing on press: a click never activates Luma's window, so the user's
            // app (and its selection) stays in front, and a lost capture can't swallow the click.
            b.Focusable = _keyboardControls;
            b.ClickMode = ClickMode.Press;
            _controls.Children.Add(b);
        }
        _mic.Click += (_, _) => Pressed("talk", TalkRequested);
        _ask.Click += (_, _) => Pressed("ask", AskRequested);
        _speaker.Click += (_, _) => Pressed("mute", MuteToggled);
        _settings.Click += (_, _) => Pressed("quick settings", QuickSettingsRequested);
        SetVoice(_voice);
        SetMuted(_muted);
        SetAskBusy(_askBusy);
    }

    // ---------------- Borderless icon buttons ----------------

    private static readonly System.Windows.Media.Effects.DropShadowEffect IconShadow = new()
    {
        Color = Colors.Black, BlurRadius = 5, ShadowDepth = 0, Opacity = 0.9,
    };

    private static readonly Brush IconInk = new SolidColorBrush(Color.FromRgb(0xF2, 0xF7, 0xFC));
    private static readonly Brush IconActive = new SolidColorBrush(Color.FromRgb(0x8A, 0xDA, 0xFF));
    private static readonly Brush IconAlert = new SolidColorBrush(Color.FromRgb(0xFF, 0x9C, 0x9C));
    // Almost-transparent fill: invisible, but the layered window still hit-tests the whole icon.
    private static readonly Brush HitFill = new SolidColorBrush(Color.FromArgb(0x01, 0, 0, 0));
    private static readonly Brush HoverFill = new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0));

    private TextBlock IconGlyph(string glyph) => new()
    {
        Text = glyph,
        FontFamily = Theme.Icons,
        FontSize = Math.Max(10, Math.Round(_button * 0.62)),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Effect = IconShadow,
    };

    private FrameworkElement CursorGlyph()
    {
        var path = Theme.CursorIcon(Math.Max(9, Math.Round(_button * 0.52)));
        path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1),
        });
        path.StrokeThickness = Math.Max(1.3, _button / 14);
        path.Effect = IconShadow;
        path.HorizontalAlignment = HorizontalAlignment.Center;
        path.VerticalAlignment = VerticalAlignment.Center;
        return path;
    }

    private Button IconButton(object content, string tooltip)
    {
        var button = new Button { Content = content, Width = _button, Height = _button, Cursor = Cursors.Hand, Foreground = IconInk, Focusable = true };
        button.ToolTip = tooltip;
        ToolTipService.SetInitialShowDelay(button, 700);
        ToolTipService.SetPlacement(button, System.Windows.Controls.Primitives.PlacementMode.Top);
        System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
        var template = new ControlTemplate(typeof(Button));
        var face = new FrameworkElementFactory(typeof(Border), "Face");
        face.SetValue(Border.BackgroundProperty, HitFill);
        face.SetValue(Border.CornerRadiusProperty, new CornerRadius(_button / 2));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        face.AppendChild(presenter);
        template.VisualTree = face;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverFill, "Face"));
        hover.Setters.Add(new Setter(ForegroundProperty, IconActive));
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BackgroundProperty, HoverFill, "Face"));
        var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(RenderTransformProperty, new ScaleTransform(0.9, 0.9, _button / 2, _button / 2)));
        var active = new Trigger { Property = TagProperty, Value = "active" };
        active.Setters.Add(new Setter(ForegroundProperty, IconActive));
        var alert = new Trigger { Property = TagProperty, Value = "alert" };
        alert.Setters.Add(new Setter(ForegroundProperty, IconAlert));
        foreach (var trigger in new[] { hover, focus, pressed, active, alert }) template.Triggers.Add(trigger);
        button.Template = template;
        return button;
    }

    private void Pressed(string what, Action action)
    {
        NoteInteraction();
        Log.Info("Pet control: " + what);
        action?.Invoke();
    }

    private void SetButtonsFocusable(bool focusable)
    {
        foreach (var b in new[] { _mic, _ask, _speaker, _settings }) if (b != null) b.Focusable = focusable;
    }

    /// <summary>Below Luma normally; above it when the work area ends right under the crystal.</summary>
    private void PositionCard()
    {
        var spriteTop = _slot + _headroom;
        var spriteBottom = spriteTop + _h;
        var visibleBottom = spriteTop + _h * OpaqueBottom;
        var above = false;
        var left = (Width - _cardW) / 2;
        if (_placed)
        {
            var vis = VisibleRectPx;
            var work = Native.MonitorAt((int)(vis.X + vis.Width / 2), (int)(vis.Y + vis.Height / 2)).Work;
            above = vis.Bottom + (_cardH + 10) * _scale > work.Bottom;
            // Shift the row inward so no icon is cut off by a side edge.
            var screenLeft = _x + left * _scale;
            var minLeft = work.Left + 2 * _scale;
            var maxLeft = work.Right - (_cardW + 2) * _scale;
            if (screenLeft < minLeft) left += (minLeft - screenLeft) / _scale;
            else if (screenLeft > maxLeft) left -= (screenLeft - maxLeft) / _scale;
            left = Math.Clamp(left, 0, Math.Max(0, Width - _cardW));
        }
        _controlsAbove = above;
        Canvas.SetLeft(_controlsCard, Math.Round(left));
        Canvas.SetTop(_controlsCard, above ? Math.Max(0, spriteTop + _h * OpaqueTop - _cardH - 4) : Math.Min(Height - _cardH, visibleBottom + 4));
        _ = spriteBottom;
    }

    // ---------------- Public intents ----------------

    /// <summary>Stop wandering and face the user (invocations, controls).</summary>
    public void Attend()
    {
        _walk = null;
        _motion.Walking = 0;
        if (_motion.Action is PetAction.Dance) _motion.Play(PetAction.None);
        NoteInteraction();
    }

    public void Play(PetAction action) { if (!_dragging) _motion.Play(action); }

    public void SetActivity(PetState state)
    {
        _activity = state;
        _motion.State = state;
        if (state != PetState.Idle) Attend();
    }

    public void SetVoice(VoiceIndicator voice)
    {
        _voice = voice;
        if (_mic == null) return;
        _mic.Tag = voice is VoiceIndicator.Listening or VoiceIndicator.Speaking or VoiceIndicator.Connecting or VoiceIndicator.Thinking ? "active" : null;
        var label = voice switch
        {
            VoiceIndicator.Connecting => "Connecting… click to stop",
            VoiceIndicator.Listening => "Listening. Click to stop talking",
            VoiceIndicator.Speaking => "Luma is speaking. Click to end the conversation",
            VoiceIndicator.Thinking => "Working on it. Click to end the conversation",
            _ => "Talk to Luma",
        };
        _mic.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(_mic, label);
        _mic.Content = IconGlyph(voice == VoiceIndicator.Off ? Theme.GlyphMic : Theme.GlyphStop);
    }

    public void SetMuted(bool muted)
    {
        _muted = muted;
        if (_speaker == null) return;
        _speaker.Content = IconGlyph(muted ? Theme.GlyphMute : Theme.GlyphSpeaker);
        var label = muted ? "Unmute Luma's voice (spoken replies are off)" : "Mute Luma's voice";
        _speaker.ToolTip = label;
        _speaker.Tag = muted ? "alert" : null;
        System.Windows.Automation.AutomationProperties.SetName(_speaker, label);
    }

    public void SetAskBusy(bool busy)
    {
        _askBusy = busy;
        if (_ask != null) _ask.Tag = busy ? "active" : null;
    }

    /// <summary>Energy 0..100 plus whether distractions drain or study restores. Saturation follows energy.</summary>
    public void SetEnergy(double energy, bool draining, bool studying, bool effectsEnabled)
    {
        _motion.Energy = energy;
        _motion.Draining = draining;
        _motion.Studying = studying;
        var e = Math.Clamp(energy / 100.0, 0, 1);
        _colourLevel = effectsEnabled ? e : 1;
    }

    /// <summary>Optional flourish: walk near (never onto) a known close-button area.</summary>
    public void FlyNear(Point? targetPx) => _flyTarget = targetPx;

    /// <summary>"Hide Luma": tuck behind the nearest side edge, leaving a small part peeking out.</summary>
    public void BeginPeek(PeekSide? side = null)
    {
        if (!_placed) RestorePlacement();
        _walk = null;
        HideControls(immediate: true);
        var vis = VisibleRectPx;
        var monitor = Native.MonitorAt((int)(vis.X + vis.Width / 2), (int)(vis.Y + vis.Height / 2));
        var work = monitor.Work;
        var chosen = side ?? (vis.X + vis.Width / 2 - work.Left < work.Right - (vis.X + vis.Width / 2) ? PeekSide.Left : PeekSide.Right);
        // Never tuck the crystal onto a neighbouring monitor if the other side is a real edge.
        if (HasNeighbour(work, chosen) && !HasNeighbour(work, Opposite(chosen))) chosen = Opposite(chosen);
        var center = SpriteCenterPx;
        _store.Update("pet-peek", s =>
        {
            if (!s.Pet.Peeking)
            {
                s.Pet.RestoreRelX = s.Pet.RelX;
                s.Pet.RestoreRelY = s.Pet.RelY;
                s.Pet.RestoreWanderPaused = s.Pet.WanderPaused;
            }
            s.Pet.Peeking = true;
            s.Pet.PeekSide = chosen;
            s.Pet.Monitor = monitor.Device;
            s.Pet.RelY = Math.Clamp((center.Y - work.Top) / Math.Max(1, work.Height), 0, 1);
        });
        PlacePeek(persist: true);
        _motion.Play(PetAction.HeadTilt);
    }

    /// <summary>Back onto the desktop at the remembered spot (Show Luma).</summary>
    public void EndPeek(bool restorePosition)
    {
        if (!Peeking) return;
        _store.Update("pet-peek", s =>
        {
            s.Pet.Peeking = false;
            s.Pet.WanderPaused = s.Pet.RestoreWanderPaused;
            if (restorePosition)
            {
                s.Pet.RelX = s.Pet.RestoreRelX;
                s.Pet.RelY = s.Pet.RestoreRelY;
            }
        });
        if (restorePosition) RestorePlacement();
        else MoveTo(_x, _y, persist: true);
        _motion.Play(PetAction.Wave);
        NoteInteraction();
    }

    private static PeekSide Opposite(PeekSide s) => s == PeekSide.Left ? PeekSide.Right : PeekSide.Left;

    private static bool HasNeighbour(Native.RECT work, PeekSide side)
    {
        var probe = new Native.POINT { X = side == PeekSide.Left ? work.Left - 4 : work.Right + 4, Y = work.Top + work.Height / 2 };
        return Native.MonitorFromPoint(probe, 0 /* MONITOR_DEFAULTTONULL */) != IntPtr.Zero;
    }

    // ---------------- Placement ----------------

    private void RestorePlacement()
    {
        var pet = _store.Current.Pet;
        _scale = Native.GetDpiForWindow(Native.Handle(this)) / 96.0;
        _placed = true;
        if (pet.Peeking) { PlacePeek(persist: false); return; }
        var monitor = Native.MonitorByDevice(pet.Monitor) ?? Native.MonitorAt(0, 0);
        var work = monitor.Work;
        var cx = work.Left + pet.RelX * work.Width;
        var cy = work.Top + pet.RelY * work.Height;
        PlaceSpriteCenter(new Point(cx, cy), persist: false);
    }

    private void OnDisplayChanged(object sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _walk = null;
            RestorePlacement(); // re-clamps; falls back to the primary monitor if ours is gone
        });

    private void PlaceSpriteCenter(Point centerPx, bool persist)
    {
        var r = SpriteLocal;
        var x = centerPx.X - (r.X + r.Width / 2) * _scale;
        var y = centerPx.Y - (r.Y + r.Height / 2) * _scale;
        MoveTo(x, y, persist);
    }

    /// <summary>Keeps Luma standing on the same spot (bottom-centre of the visible crystal), e.g. after resizing.</summary>
    private void PlaceVisibleBottomCenter(Point px, bool persist)
    {
        var r = SpriteLocal;
        var x = px.X - (r.X + r.Width * (OpaqueLeft + OpaqueRight) / 2) * _scale;
        var y = px.Y - (r.Y + r.Height * OpaqueBottom) * _scale;
        MoveTo(x, y, persist);
    }

    /// <summary>Peek placement: most of the crystal past the side edge, vertically inside the work area.</summary>
    private void PlacePeek(bool persist)
    {
        var pet = _store.Current.Pet;
        var monitor = Native.MonitorByDevice(pet.Monitor) ?? Native.MonitorAt(0, 0);
        var work = monitor.Work;
        var spriteW = _w * _scale;
        var showing = PeekShowingPx();
        // Sprite left edge so that only `showing` px of the opaque crystal remain on screen.
        var spriteLeft = pet.PeekSide == PeekSide.Right
            ? work.Right - showing - spriteW * OpaqueLeft
            : work.Left + showing - spriteW * OpaqueRight;
        var cy = work.Top + pet.RelY * work.Height;
        var x = spriteLeft - (Width - _w) / 2 * _scale;
        var y = cy - (_slot + _headroom + _h / 2) * _scale;
        _x = x;
        _y = ClampVertical(y, work);
        Native.MoveWindowPx(this, (int)Math.Round(_x), (int)Math.Round(_y));
        Moved?.Invoke();
        if (persist) PersistPlacement();
    }

    /// <summary>How much of the crystal (physical px) stays on screen while peeking.</summary>
    private double PeekShowingPx()
    {
        var visW = _w * _scale * (OpaqueRight - OpaqueLeft);
        return Math.Min(visW * 0.6, Math.Max(visW * PeekVisibleFraction, PeekMinVisibleDip * _scale));
    }

    private double ClampVertical(double y, Native.RECT work)
    {
        var top = y + (_slot + _headroom + _h * OpaqueTop) * _scale;
        var bottom = y + (_slot + _headroom + _h * OpaqueBottom) * _scale;
        if (top < work.Top) y += work.Top - top;
        if (bottom > work.Bottom) y -= bottom - work.Bottom;
        return y;
    }

    /// <summary>Keeps the visible crystal inside the work area of the monitor it is on.</summary>
    private (double X, double Y) Clamp(double x, double y, bool allowPeekOverhang = false)
    {
        var vis = Visible(new Rect(x + (Width - _w) / 2 * _scale, y + (_slot + _headroom) * _scale, _w * _scale, _h * _scale));
        var monitor = Native.MonitorAt((int)(vis.X + vis.Width / 2), (int)(vis.Y + vis.Height / 2));
        var work = monitor.Work;
        var overhang = allowPeekOverhang ? Math.Max(0, vis.Width - PeekShowingPx()) : 0;
        if (vis.Left < work.Left - overhang) x += work.Left - overhang - vis.Left;
        if (vis.Right > work.Right + overhang) x -= vis.Right - work.Right - overhang;
        if (vis.Top < work.Top) y += work.Top - vis.Top;
        if (vis.Bottom > work.Bottom) y -= vis.Bottom - work.Bottom;
        return (x, y);
    }

    private void MoveTo(double x, double y, bool persist, bool allowPeekOverhang = false)
    {
        (x, y) = Clamp(x, y, allowPeekOverhang);
        _x = x;
        _y = y;
        Native.MoveWindowPx(this, (int)Math.Round(x), (int)Math.Round(y));
        PositionCard();
        Moved?.Invoke();
        if (persist) PersistPlacement();
    }

    private void PersistPlacement()
    {
        var center = SpriteCenterPx;
        var monitor = Native.MonitorAt((int)center.X, (int)center.Y);
        var work = monitor.Work;
        var peeking = Peeking;
        _store.Update("pet-position", s =>
        {
            s.Pet.Monitor = monitor.Device;
            if (!peeking) s.Pet.RelX = Math.Clamp((center.X - work.Left) / Math.Max(1, work.Width), 0, 1);
            s.Pet.RelY = Math.Clamp((center.Y - work.Top) / Math.Max(1, work.Height), 0, 1);
        });
    }

    // ---------------- Input ----------------

    private void NoteInteraction() => _lastInteractionMs = _clock.Elapsed.TotalMilliseconds;

    private void SpriteDown(object sender, MouseButtonEventArgs e)
    {
        if (!_sprite.CaptureMouse()) return;
        _pressed = true;
        _dragging = false;
        _pressCursor = Native.CursorPx();
        _pressWindow = new Point(_x, _y);
        _lastDragX = _pressCursor.X;
        Attend();
        e.Handled = true;
    }

    private void SpriteMove(object sender, MouseEventArgs e)
    {
        if (!_pressed || e.LeftButton != MouseButtonState.Pressed) return;
        var now = Native.CursorPx();
        var threshold = Math.Max(4, SystemParameters.MinimumHorizontalDragDistance) * _scale;
        if (!_dragging && Math.Abs(now.X - _pressCursor.X) < threshold && Math.Abs(now.Y - _pressCursor.Y) < threshold) return;
        if (!_dragging)
        {
            _dragging = true;
            _motion.Dragging = true;
            HideControls(immediate: true);
        }
        var dx = now.X - _lastDragX;
        if (Math.Abs(dx) > 0.6) _motion.Walking = dx > 0 ? 1 : -1;
        _lastDragX = now.X;
        // A peeking Luma can be pulled out from behind its edge.
        MoveTo(_pressWindow.X + now.X - _pressCursor.X, _pressWindow.Y + now.Y - _pressCursor.Y, persist: false, allowPeekOverhang: Peeking);
        e.Handled = true;
    }

    private void SpriteUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        var wasDragging = _dragging;
        EndPress(cancelled: false);
        if (wasDragging)
        {
            if (Peeking) FinishPeekDrag();
            else PersistPlacement();
        }
        else if (Peeking)
        {
            _motion.Play(PetAction.Jump); // a click on the peeking part just says hi; drag it out to restore
        }
        else
        {
            var now = _clock.Elapsed.TotalMilliseconds;
            // luma.js: click → jump (wake from sleep), double-click → wave. Both reveal the controls.
            if (now - _lastClickMs < 380) _motion.Play(PetAction.Wave);
            else _motion.Play(_motion.State == PetState.Sleep ? PetAction.Stretch : PetAction.Jump);
            if (_motion.State == PetState.Sleep) _motion.State = PetState.Idle;
            _lastClickMs = now;
            ShowControls();
        }
        e.Handled = true;
    }

    /// <summary>Dragged out far enough (most of the crystal visible) → back to normal; otherwise tuck again.</summary>
    private void FinishPeekDrag()
    {
        var vis = VisibleRectPx;
        var work = Native.MonitorAt((int)(vis.X + vis.Width / 2), (int)(vis.Y + vis.Height / 2)).Work;
        var onscreen = Math.Max(0, Math.Min(vis.Right, work.Right) - Math.Max(vis.Left, work.Left));
        if (onscreen >= vis.Width * 0.6)
        {
            EndPeek(restorePosition: false);
            PeekEndedByDrag?.Invoke();
        }
        else
        {
            var center = SpriteCenterPx;
            _store.Update("pet-peek", s =>
            {
                s.Pet.PeekSide = center.X < work.Left + work.Width / 2.0 ? PeekSide.Left : PeekSide.Right;
                s.Pet.RelY = Math.Clamp((center.Y - work.Top) / Math.Max(1, work.Height), 0, 1);
            });
            PlacePeek(persist: true);
        }
    }

    private void EndPress(bool cancelled)
    {
        if (!_pressed) return;
        _pressed = false;
        if (_sprite.IsMouseCaptured) _sprite.ReleaseMouseCapture();
        if (_dragging)
        {
            _dragging = false;
            _motion.Dragging = false;
            _motion.Walking = 0;
            if (cancelled) { if (Peeking) FinishPeekDrag(); else PersistPlacement(); }
        }
        NoteInteraction();
        _nextAmbientMs = _clock.Elapsed.TotalMilliseconds + 6100;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var step = 16 * _scale;
        var delta = e.Key switch { Key.Left => new Vector(-step, 0), Key.Right => new Vector(step, 0), Key.Up => new Vector(0, -step), Key.Down => new Vector(0, step), _ => default };
        if (delta != default && !Peeking)
        {
            Attend();
            MoveTo(_x + delta.X, _y + delta.Y, persist: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _keyboardControls = false;
            HideControls(immediate: false);
            e.Handled = true;
        }
    }

    /// <summary>Keyboard route to the hover controls (from tray/menu): activates and focuses the row.</summary>
    public void FocusControls()
    {
        if (Peeking) return;
        ShowControls();
        _keyboardControls = true;
        SetButtonsFocusable(true);
        Activate();
        _mic.Focus();
    }

    private void ShowControls()
    {
        _outsideSinceMs = -1;
        if (_controlsShown || Peeking) return;
        _controlsShown = true;
        PositionCard();
        Attend();
        Theme.FadeIn(_controlsCard, _store.Current.Pet.ReducedMotion ? 1 : 120);
        HoverChanged?.Invoke(true);
    }

    /// <summary>Hides the row; once faded it is collapsed, so it stops intercepting desktop clicks.</summary>
    public void HideControls(bool immediate)
    {
        if (_keyboardControls) SetButtonsFocusable(false);
        _keyboardControls = false;
        if (!_controlsShown) return;
        _controlsShown = false;
        _outsideSinceMs = -1;
        if (immediate || _store.Current.Pet.ReducedMotion)
        {
            _controlsCard.BeginAnimation(OpacityProperty, null);
            _controlsCard.Opacity = 0;
            _controlsCard.Visibility = Visibility.Collapsed;
        }
        else Theme.FadeOut(_controlsCard, 160);
        HoverChanged?.Invoke(false);
    }

    /// <summary>Luma, the band where its controls appear, the row itself and any open popover.</summary>
    private bool InInteractionRegion(Point cursor, out bool onCrystal)
    {
        var vis = VisibleRectPx;
        var inflate = 6 * _scale;
        var crystal = vis;
        crystal.Inflate(inflate, inflate);
        onCrystal = crystal.Contains(cursor);
        if (onCrystal) return true;
        var bandW = Math.Max(vis.Width, _cardW * _scale) + inflate * 2;
        var bandX = vis.X + vis.Width / 2 - bandW / 2;
        var band = _controlsAbove
            ? new Rect(bandX, vis.Top - (_cardH + 10) * _scale, bandW, (_cardH + 10) * _scale)
            : new Rect(bandX, vis.Bottom, bandW, (_cardH + 10) * _scale);
        if (band.Contains(cursor)) return true;
        if (_controlsShown)
        {
            var card = CardRectPx;
            card.Inflate(inflate, inflate);
            if (card.Contains(cursor)) return true;
        }
        if (HoverExtension?.Invoke() is { } extra && extra.Contains(cursor)) return true;
        return false;
    }

    // ---------------- Animation & behaviour ----------------

    private void Tick()
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        var dt = Math.Min(50, now - _lastTickMs);
        _lastTickMs = now;

        if (now - _lastFullscreenCheck > 2000)
        {
            _lastFullscreenCheck = now;
            UpdateFullscreenVisibility();
        }
        if (_hiddenForFullscreen) return;

        var cursor = Native.CursorPx();
        var sprite = SpriteRectPx;
        var center = new Point(sprite.X + sprite.Width / 2, sprite.Y + sprite.Height / 2);
        _motion.LookAt(cursor.X - center.X, cursor.Y - center.Y);

        // Hover controls: show over Luma or the band where they appear; keep them while the pointer
        // stays anywhere in the combined region; hide after a short delay once it leaves.
        if (!_dragging && !Peeking)
        {
            var inside = InInteractionRegion(cursor, out var onCrystal);
            if (inside)
            {
                _outsideSinceMs = -1;
                if (!_controlsShown) ShowControls();
            }
            else if (_controlsShown)
            {
                var keyboard = _keyboardControls && IsActive && IsKeyboardFocusWithin;
                if (keyboard) _outsideSinceMs = -1;
                else
                {
                    if (_outsideSinceMs < 0) _outsideSinceMs = now;
                    if (now - _outsideSinceMs > HideDelayMs) HideControls(immediate: false);
                }
            }
        }
        else if (_controlsShown && Peeking) HideControls(immediate: true);

        if (_motion.Energy <= 0 && _walk != null && !_dragging)
        {
            _walk = null;
            _motion.Walking = 0;
            _motion.Running = false;
            PersistPlacement();
        }
        AdvanceWalk(now);
        Behave(now);
        _motion.Advance(dt);
        _sprite.Update(_motion.Pose(), _colourLevel, now);
    }

    private void UpdateFullscreenVisibility()
    {
        var hide = _store.Current.Pet.Fullscreen == FullscreenBehavior.Hide && Native.FullscreenAppActive()
            && ForegroundOnOurMonitor();
        if (hide == _hiddenForFullscreen) return;
        _hiddenForFullscreen = hide;
        if (hide) { Hide(); }
        else
        {
            Show();
            if (Peeking) PlacePeek(persist: false); else MoveTo(_x, _y, persist: false);
        }
        Moved?.Invoke();
    }

    private bool ForegroundOnOurMonitor()
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        var ours = Native.MonitorOf(this).Device;
        var theirs = Native.Describe(Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST)).Device;
        return string.Equals(ours, theirs, StringComparison.OrdinalIgnoreCase);
    }

    private void AdvanceWalk(double now)
    {
        if (_walk is not { } w || _dragging || Peeking) { if (Peeking) _walk = null; return; }
        var t = Math.Clamp((now - w.Start) / w.Duration, 0, 1);
        var e = t * t * (3 - 2 * t); // luma.js ease
        _motion.Walking = w.ToX >= w.FromX ? 1 : -1;
        _motion.Running = w.Run;
        MoveTo(w.FromX + (w.ToX - w.FromX) * e, w.FromY + (w.ToY - w.FromY) * e, persist: false);
        if (t >= 1)
        {
            _walk = null;
            _motion.Walking = 0;
            _motion.Running = false;
            PersistPlacement();
            if (_random.NextDouble() < 0.25) _motion.Play(PetAction.HeadTilt);
        }
    }

    private bool Busy => _pressed || _dragging || _controlsShown || _activity != PetState.Idle
        || _voice != VoiceIndicator.Off || _motion.ActionActive;

    private bool CanWander => !_store.Current.Pet.WanderPaused && !Peeking;

    private void Behave(double now)
    {
        var pet = _store.Current.Pet;
        if (Busy || _walk != null || _motion.Energy <= 0) return;

        // Fly-to-close flourish (only with reliable bounds; never covers the button).
        if (_flyTarget is { } target && pet.Movement != MovementFrequency.Off && !pet.ReducedMotion && CanWander)
        {
            _flyTarget = null;
            var sprite = SpriteRectPx;
            var toCenterX = target.X - sprite.Width * 0.9;
            var toCenterY = target.Y + sprite.Height * 0.9;
            StartWalk(toCenterX - (sprite.X + sprite.Width / 2), toCenterY - (sprite.Y + sprite.Height / 2), run: true);
            return;
        }
        _flyTarget = null;

        if (now < _nextAmbientMs) return;
        var idleFor = UserIdleMs();
        var sleepAfter = pet.Personality == Personality.Sleepy ? 120000 : 300000;
        if (idleFor > sleepAfter && _motion.State != PetState.Sleep && !_motion.Draining)
        {
            _motion.State = PetState.Sleep;
            _nextAmbientMs = now + 20000;
            return;
        }
        if (_motion.State == PetState.Sleep)
        {
            if (idleFor < 4000) { _motion.State = PetState.Idle; _motion.Play(PetAction.Stretch); }
            _nextAmbientMs = now + 3000;
            return;
        }

        var (minS, maxS) = pet.Movement switch
        {
            MovementFrequency.Off => (60.0, 120.0),
            MovementFrequency.Calm => (45.0, 90.0),
            MovementFrequency.Lively => (8.0, 20.0),
            _ => (18.0, 40.0),
        };
        _nextAmbientMs = now + (minS + _random.NextDouble() * (maxS - minS)) * 1000;
        if (_motion.Energy < 20) { if (_random.NextDouble() < 0.4) _motion.Play(PetAction.HeadTilt); return; }

        if (now > _nextDanceMs && pet.Personality == Personality.Playful && !pet.ReducedMotion && _motion.Energy > 60 && !Peeking)
        {
            _nextDanceMs = now + (8 + _random.NextDouble() * 7) * 60000;
            _motion.Play(PetAction.Dance);
            return;
        }

        var roll = _random.NextDouble();
        var wanderChance = pet.Movement == MovementFrequency.Off || pet.ReducedMotion || !CanWander ? 0 : pet.Personality == Personality.Gentle ? 0.45 : 0.6;
        if (roll < wanderChance)
        {
            var vis = VisibleRectPx;
            var cx = vis.X + vis.Width / 2;
            var work = Native.MonitorAt((int)cx, (int)(vis.Y + vis.Height / 2)).Work;
            var distance = (80 + _random.NextDouble() * 360) * _scale * (_random.NextDouble() < 0.5 ? -1 : 1);
            // The whole usable width, edge to edge: Clamp keeps the visible crystal inside.
            var targetX = Math.Clamp(cx + distance, work.Left + vis.Width / 2, work.Right - vis.Width / 2);
            var dy = _random.NextDouble() < 0.3 ? (_random.NextDouble() - 0.5) * 160 * _scale : 0;
            StartWalk(targetX - cx, dy, run: _random.NextDouble() < 0.12);
        }
        else
        {
            var choices = pet.Personality switch
            {
                Personality.Playful => new[] { PetAction.Wave, PetAction.Jump, PetAction.Shimmer, PetAction.HeadTilt, PetAction.Stretch },
                Personality.Sleepy => new[] { PetAction.Stretch, PetAction.HeadTilt, PetAction.Shimmer },
                _ => new[] { PetAction.HeadTilt, PetAction.Shimmer, PetAction.Stretch, PetAction.Wave },
            };
            _motion.Play(choices[_random.Next(choices.Length)]);
        }
    }

    private void StartWalk(double dxPx, double dyPx, bool run)
    {
        var distance = Math.Sqrt(dxPx * dxPx + dyPx * dyPx);
        if (distance < 12 * _scale) return;
        var speed = (run ? 225 : 75) * _scale * Math.Max(0.6, SpriteWidth / 150) * _motion.SpeedFactor; // luma.js px/s
        var duration = Math.Max(run ? 450 : 1000, distance / speed * 1000);
        _walk = (_x, _y, _x + dxPx, _y + dyPx, _clock.Elapsed.TotalMilliseconds, duration, run);
    }

    // ---------------- Test hooks (automation and manual QA) ----------------

    /// <summary>Moves the crystal's visible centre to a screen point (clamped like a drag). Used by QA tooling.</summary>
    public void MoveVisibleCenterTo(Point px, bool persist = true)
    {
        var vis = VisibleRectPx;
        MoveTo(_x + px.X - (vis.X + vis.Width / 2), _y + px.Y - (vis.Y + vis.Height / 2), persist);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    private static double UserIdleMs()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? (uint)Environment.TickCount - info.dwTime : 0;
    }
}
