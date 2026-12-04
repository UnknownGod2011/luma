using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Luma.Core;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;

namespace Luma.UI;

public enum BubbleKind { Voice, Ask, Notice }

/// <summary>
/// Luma's speech bubble. Attached to the pet (above, flipping below/beside near edges),
/// non-activating unless the user types. Text reveals with a typewriter animation that
/// catches up with fast streams; older lines scroll upward under a soft fade, and the
/// height eases smoothly up to a bounded maximum. The full text lives in the Transcript.
/// </summary>
public sealed class BubbleWindow : Window
{
    private const double CardWidth = 344;
    private const double BodyMax = 172;

    private readonly Grid _root = new();
    private readonly Border _card;
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { FontFamily = Theme.Display, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { FontFamily = Theme.Text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _userLine = new() { FontFamily = Theme.Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxHeight = 38, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _body = new() { FontFamily = Theme.Text, FontSize = 14, TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
    private readonly ScrollViewer _scroll;
    private readonly Border _bodyHost;
    private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Grid _inputRow = new() { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBox _input;
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Button _copy, _insert, _expand, _type, _stop, _close;
    private readonly Path _tailDown, _tailUp;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly StreamReveal _reveal = new();
    private double _lastTick;
    private double _bodyHeight;
    private bool _followTail = true;
    private bool _activatable;
    private double _hideAtMs = double.MaxValue;
    private double _hideAfterRevealMs = -1; // fade this long after the text has fully appeared
    private double _lastRenderMs;
    private string _rendered = "";
    private Func<Rect> _anchorPx;
    private bool _below;

    public BubbleWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Luma speech";
        FontFamily = Theme.Text;
        UseLayoutRounding = true;

        _copy = Small(Theme.GlyphCopy, "Copy the full answer");
        _insert = Small(Theme.GlyphInsert, "Insert into the original app");
        _expand = Small(Theme.GlyphExpand, "Open the full answer");
        _type = Small(Theme.GlyphKeyboard, "Type a message");
        _stop = Small(Theme.GlyphStop, "Stop");
        _close = Small(Theme.GlyphClose, "Dismiss (Esc)");
        foreach (var b in new[] { _type, _copy, _insert, _expand, _stop, _close }) _actions.Children.Add(b);
        _copy.Click += (_, _) => CopyRequested?.Invoke();
        _insert.Click += (_, _) => InsertRequested?.Invoke();
        _expand.Click += (_, _) => ExpandRequested?.Invoke();
        _stop.Click += (_, _) => StopRequested?.Invoke();
        _close.Click += (_, _) => { CloseRequested?.Invoke(); FadeAway(); };
        _type.Click += (_, _) => ShowInput("Type to Jarvis…");

        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_actions, Dock.Right);
        header.Children.Add(_actions);
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(_dot);
        _title.Margin = new Thickness(8, 0, 0, 0);
        titleRow.Children.Add(_title);
        titleRow.Children.Add(_status);
        header.Children.Add(titleRow);

        _scroll = new ScrollViewer
        {
            Content = _body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            CanContentScroll = false,
        };
        _scroll.ScrollChanged += (_, e) =>
        {
            if (e.ExtentHeightChange == 0) _followTail = _scroll.VerticalOffset >= _scroll.ScrollableHeight - 2;
            UpdateFade();
        };
        _bodyHost = new Border { Child = _scroll, Margin = new Thickness(0, 8, 0, 0), ClipToBounds = true };

        _input = new TextBox { Tag = "Type to Jarvis…", MinHeight = 36, AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MaxHeight = 90 };
        var send = Theme.RoundButton(Theme.Glyph(Theme.GlyphSend, 13), "Send", 34);
        send.Margin = new Thickness(8, 0, 0, 0);
        send.Click += (_, _) => Submit();
        _inputRow.ColumnDefinitions.Add(new ColumnDefinition());
        _inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _inputRow.Children.Add(_input);
        Grid.SetColumn(send, 1);
        _inputRow.Children.Add(send);
        _input.PreviewMouseDown += (_, _) => EnableTyping();
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { Submit(); e.Handled = true; }
        };

        var content = new StackPanel();
        content.Children.Add(header);
        content.Children.Add(_userLine);
        content.Children.Add(_bodyHost);
        content.Children.Add(_chips);
        content.Children.Add(_inputRow);

        _card = new Border
        {
            Child = content,
            Width = CardWidth,
            Padding = new Thickness(14, 11, 12, 13),
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(1),
            Effect = Theme.SoftShadow(22, 0.38),
        };
        System.Windows.Automation.AutomationProperties.SetName(_card, "Luma speech bubble");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_body, System.Windows.Automation.AutomationLiveSetting.Polite);

        _tailDown = Tail(down: true);
        _tailUp = Tail(down: false);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_tailUp, 0);
        Grid.SetRow(_card, 1);
        Grid.SetRow(_tailDown, 2);
        _root.Children.Add(_tailUp);
        _root.Children.Add(_card);
        _root.Children.Add(_tailDown);
        _root.Margin = new Thickness(16, 6, 16, 14);
        _root.RenderTransform = _scale;
        _root.RenderTransformOrigin = new Point(0.5, 1);
        Content = _root;
        ApplyTheme();

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Tick();

        SourceInitialized += (_, _) => Native.MakeOverlay(this, clickThrough: false, noActivate: true);
        SizeChanged += (_, _) => Reposition();
        Deactivated += (_, _) => DisableTyping();
        PreviewKeyDown += OnKey;
        // Reading with the pointer on the bubble holds it; leaving lets it fade shortly after.
        MouseEnter += (_, _) => { if (_hideAtMs != double.MaxValue) { _hideAtMs = double.MaxValue; _resumeHideOnLeave = true; } };
        MouseLeave += (_, _) => { if (_resumeHideOnLeave && _inputRow.Visibility != Visibility.Visible) { _resumeHideOnLeave = false; ScheduleHide(_chips.Visibility == Visibility.Visible ? 12000 : 1800); } };
    }

    public event Action CopyRequested;
    public event Action InsertRequested;
    public event Action ExpandRequested;
    public event Action StopRequested;
    public event Action CloseRequested;
    public event Action<string> Submitted;
    public event Action<string> ChipPicked;

    public BubbleKind Kind { get; private set; } = BubbleKind.Voice;
    public bool ReducedMotion { get; set; }
    public double AutoHideMs { get; set; } = 2600;
    private bool _resumeHideOnLeave;
    public string FullText => _reveal.Target;
    public bool IsOpen => IsVisible && _root.Opacity > 0.01;

    public void Attach(Func<Rect> anchorPx) => _anchorPx = anchorPx;

    public void ApplyTheme()
    {
        _card.Background = Theme.Glass;
        _card.BorderBrush = Theme.Line;
        _title.Foreground = Theme.Ink;
        _status.Foreground = Theme.Muted;
        _userLine.Foreground = Theme.Muted;
        _body.Foreground = Theme.Ink;
        _tailDown.Fill = _tailUp.Fill = Theme.Glass;
        _tailDown.Stroke = _tailUp.Stroke = Theme.Line;
    }

    // ------------------------------------------------------------ content API

    /// <summary>Starts a fresh exchange in the bubble.</summary>
    public void Begin(BubbleKind kind, string title, string status, bool showStop, bool canInsert = false, bool present = true)
    {
        Kind = kind;
        _title.Text = title;
        SetStatus(status);
        _userLine.Visibility = Visibility.Collapsed;
        _userLine.Text = "";
        _chips.Children.Clear();
        _chips.Visibility = Visibility.Collapsed;
        HideInput();
        _reveal.Reset();
        _reveal.Instant = ReducedMotion;
        _rendered = "";
        _body.Inlines.Clear();
        _body.Visibility = Visibility.Collapsed;
        _followTail = true;
        _stop.Visibility = showStop ? Visibility.Visible : Visibility.Collapsed;
        _insert.Visibility = canInsert ? Visibility.Visible : Visibility.Collapsed;
        _copy.Visibility = Visibility.Collapsed;
        _expand.Visibility = Visibility.Collapsed;
        _type.Visibility = kind == BubbleKind.Voice ? Visibility.Visible : Visibility.Collapsed;
        CancelHide();
        if (present) Present();
        else if (IsVisible) Hide(); // prepared silently: it appears when Luma has something to say
    }

    /// <summary>A new response is starting: no earlier fade may cut it off halfway.</summary>
    public void CancelHide()
    {
        _hideAtMs = double.MaxValue;
        _hideAfterRevealMs = -1;
        _resumeHideOnLeave = false;
        _fadingOut = false;
        _root.BeginAnimation(OpacityProperty, null);
        if (IsVisible) _root.Opacity = 1;
    }

    private bool _fadingOut;

    public void SetTitle(string title) => _title.Text = title ?? "";

    public void SetInsertVisible(bool visible) => _insert.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    public void SetStatus(string text, string tone = "info")
    {
        _status.Text = text ?? "";
        _dot.Fill = tone switch
        {
            "listening" => Theme.Accent,
            "working" => Theme.LavenderBrush,
            "error" => Theme.DangerBrush,
            "done" => Theme.SuccessBrush,
            _ => Theme.Faint,
        };
        if (tone == "error" && !_dot.IsMouseOver) Pulse();
    }

    public void SetUserLine(string text)
    {
        _userLine.Text = string.IsNullOrWhiteSpace(text) ? "" : "You · " + text.Trim();
        _userLine.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Starts a new assistant message inside the current exchange.</summary>
    public void BeginAnswer()
    {
        CancelHide();
        _reveal.Reset();
        _reveal.Instant = ReducedMotion;
        _rendered = "";
        _body.Inlines.Clear();
        _followTail = true;
    }

    public void AppendAnswer(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return;
        if (_fadingOut) CancelHide(); // new words never land in a bubble that is fading out
        _reveal.Append(delta);
        _body.Visibility = Visibility.Visible;
        _copy.Visibility = Visibility.Visible;
        _expand.Visibility = Visibility.Visible;
        _hideAtMs = double.MaxValue;
        _hideAfterRevealMs = -1;
        if (!IsVisible || _root.Opacity < 0.5) Present();
        EnsureTicking();
    }

    /// <summary>The response is complete: once its text has fully appeared, the bubble fades.</summary>
    public void CompleteAnswer(bool showStop = false, double lingerMs = -1)
    {
        _reveal.SourceComplete = true;
        _stop.Visibility = showStop ? Visibility.Visible : Visibility.Collapsed;
        if (_inputRow.Visibility != Visibility.Visible) _hideAfterRevealMs = lingerMs >= 0 ? lingerMs : AutoHideMs;
        EnsureTicking();
    }

    /// <summary>Shows a short message from Luma (nudges, notices, errors).</summary>
    public void Notice(string title, string message, string tone = "info", double hideAfterMs = 6500)
    {
        Begin(BubbleKind.Notice, title, "", showStop: false);
        SetStatus("", tone);
        AppendAnswer(message);
        CompleteAnswer(lingerMs: Math.Max(1200, hideAfterMs - 1500));
        _copy.Visibility = Visibility.Collapsed;
        _expand.Visibility = Visibility.Collapsed;
    }

    public void ShowChips(IEnumerable<(string Id, string Label)> chips)
    {
        _chips.Children.Clear();
        foreach (var (id, label) in chips)
        {
            var chip = Theme.TextButton(label, primary: false, height: 30);
            chip.Margin = new Thickness(0, 0, 6, 6);
            chip.Padding = new Thickness(12, 0, 12, 0);
            var captured = id;
            chip.Click += (_, _) => ChipPicked?.Invoke(captured);
            _chips.Children.Add(chip);
        }
        _chips.Visibility = _chips.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Present();
    }

    public void HideChips()
    {
        _chips.Children.Clear();
        _chips.Visibility = Visibility.Collapsed;
    }

    public void ShowInput(string placeholder)
    {
        _input.Tag = placeholder;
        _inputRow.Visibility = Visibility.Visible;
        _hideAtMs = double.MaxValue;
        Present();
        EnableTyping();
    }

    public void HideInput()
    {
        _inputRow.Visibility = Visibility.Collapsed;
        _input.Text = "";
        DisableTyping();
    }

    public void SetStopVisible(bool visible) => _stop.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    public void ScheduleHide(double ms)
    {
        if (ms <= 0) return;
        _hideAfterRevealMs = -1;
        _hideAtMs = _clock.Elapsed.TotalMilliseconds + ms;
        EnsureTicking();
    }

    public void FadeAway()
    {
        _hideAtMs = double.MaxValue;
        _hideAfterRevealMs = -1;
        _resumeHideOnLeave = false;
        HideInput();
        if (!IsVisible) return;
        if (ReducedMotion) { Hide(); return; }
        _fadingOut = true;
        var fade = new DoubleAnimation(_root.Opacity, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new QuadraticEase() };
        fade.Completed += (_, _) => { if (_fadingOut && _root.Opacity < 0.02) { _fadingOut = false; Hide(); } };
        _root.BeginAnimation(OpacityProperty, fade);
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, TimeSpan.FromMilliseconds(170)));
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, TimeSpan.FromMilliseconds(170)));
    }

    // ------------------------------------------------------------ presentation

    private void Present()
    {
        if (_fadingOut) { _fadingOut = false; _root.BeginAnimation(OpacityProperty, null); _root.Opacity = 0; }
        var wasVisible = IsVisible && _root.Opacity > 0.5;
        if (!IsVisible) Show();
        if (!wasVisible)
        {
            if (ReducedMotion)
            {
                _root.BeginAnimation(OpacityProperty, null);
                _root.Opacity = 1;
            }
            else
            {
                _root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
                var grow = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } };
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            }
        }
        EnsureTicking();
        Reposition();
    }

    private void EnsureTicking()
    {
        _lastTick = _clock.Elapsed.TotalMilliseconds;
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void Tick()
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        var dt = now - _lastTick;
        _lastTick = now;
        var changed = _reveal.Tick(dt);
        if (changed && (now - _lastRenderMs > 45 || _reveal.Caught))
        {
            _lastRenderMs = now;
            var visible = _reveal.Visible;
            if (visible != _rendered)
            {
                _rendered = visible;
                Markdown.FillInlines(_body.Inlines, visible + (_reveal.Caught && _reveal.SourceComplete ? "" : "▍"));
            }
        }
        else if (!changed && _reveal.Caught && _reveal.SourceComplete && _rendered.Length == _reveal.Length
                 && _body.Inlines.LastInline is System.Windows.Documents.Run caret && caret.Text.EndsWith("▍"))
        {
            Markdown.FillInlines(_body.Inlines, _rendered);
        }

        // Ease the body height toward its content (bounded), then keep the newest line in view.
        _body.Measure(new Size(CardWidth - 26, double.PositiveInfinity));
        var target = _body.Visibility == Visibility.Visible ? Math.Min(BodyMax, _body.DesiredSize.Height) : 0;
        var next = ReducedMotion ? target : _bodyHeight + (target - _bodyHeight) * Math.Min(1, dt / 70.0);
        if (Math.Abs(next - target) < 0.5) next = target;
        if (Math.Abs(next - _bodyHeight) > 0.01)
        {
            _bodyHeight = next;
            _bodyHost.Height = _bodyHeight;
            _scroll.Height = _bodyHeight;
        }
        if (_followTail) _scroll.ScrollToEnd();

        if (_hideAfterRevealMs >= 0 && _reveal.Caught && _reveal.SourceComplete && !IsMouseOver)
        {
            _hideAtMs = now + _hideAfterRevealMs;
            _hideAfterRevealMs = -1;
        }
        if (now >= _hideAtMs) FadeAway();

        var idle = _reveal.Caught && Math.Abs(_bodyHeight - target) < 0.5 && _hideAtMs == double.MaxValue && _hideAfterRevealMs < 0;
        if (idle && !(_body.Inlines.LastInline is System.Windows.Documents.Run r && r.Text.EndsWith("▍"))) _timer.Stop();
    }

    private void UpdateFade()
    {
        if (_scroll.VerticalOffset <= 1)
        {
            _scroll.OpacityMask = null;
            return;
        }
        var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), Math.Min(0.35, 26 / Math.Max(1, _scroll.ActualHeight))));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 1));
        _scroll.OpacityMask = mask;
    }

    /// <summary>Places the bubble above Luma (or below/beside near edges), clear of the control row.</summary>
    public void Reposition()
    {
        if (!IsVisible || _anchorPx == null) return;
        var anchor = _anchorPx();
        if (anchor.Width <= 0) return;
        var rect = Native.WindowRectPx(this);
        double w = rect.Width, h = rect.Height;
        if (w <= 0 || h <= 0) return;
        var monitor = Native.MonitorAt((int)(anchor.X + anchor.Width / 2), (int)(anchor.Y + anchor.Height / 2));
        var work = monitor.Work;
        var s = monitor.Scale;
        var cx = anchor.X + anchor.Width / 2;

        var above = anchor.Y + anchor.Height * 0.08 - h + 10 * s;
        var below = anchor.Bottom + 50 * s; // leave room for Luma's control row
        _below = above < work.Top && below + h <= work.Bottom;
        double x = cx - w / 2, y = _below ? below - 6 * s : above;
        if (!_below && above < work.Top)
        {
            // Neither above nor below fits: sit beside Luma on the roomier side.
            var right = anchor.Right + 4 * s;
            x = right + w <= work.Right ? right : anchor.X - w - 4 * s;
            y = anchor.Y + anchor.Height / 2 - h / 2;
        }
        x = Math.Clamp(x, work.Left + 2, Math.Max(work.Left + 2, work.Right - w - 2));
        y = Math.Clamp(y, work.Top + 2, Math.Max(work.Top + 2, work.Bottom - h - 2));

        _tailDown.Visibility = _below ? Visibility.Collapsed : Visibility.Visible;
        _tailUp.Visibility = _below ? Visibility.Visible : Visibility.Collapsed;
        var tailX = (cx - x) / s - 16 - 9; // window margin + half tail
        var margin = new Thickness(Math.Clamp(tailX, 22, CardWidth - 40), 0, 0, 0);
        _tailDown.Margin = _tailUp.Margin = margin;
        _scale.CenterY = _below ? 0 : 1;
        _root.RenderTransformOrigin = new Point(Math.Clamp((tailX + 25) / (CardWidth + 32), 0.1, 0.9), _below ? 0 : 1);
        Native.MoveWindowPx(this, (int)Math.Round(x), (int)Math.Round(y));
    }

    // ------------------------------------------------------------ typing

    private void EnableTyping()
    {
        if (_activatable) return;
        _activatable = true;
        Native.MakeOverlay(this, clickThrough: false, noActivate: false);
        Activate();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { _input.Focus(); Keyboard.Focus(_input); });
    }

    private void DisableTyping()
    {
        if (!_activatable) return;
        _activatable = false;
        Native.MakeOverlay(this, clickThrough: false, noActivate: true);
    }

    private void Submit()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0) return;
        _input.Text = "";
        Submitted?.Invoke(text);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_inputRow.Visibility == Visibility.Visible && _input.Text.Length > 0) _input.Text = "";
            else { CloseRequested?.Invoke(); FadeAway(); }
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------ helpers

    private void Pulse()
    {
        if (ReducedMotion) return;
        var a = new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(420)) { AutoReverse = false };
        _dot.BeginAnimation(OpacityProperty, a);
    }

    private static Button Small(string glyph, string tip)
    {
        var b = Theme.RoundButton(Theme.Glyph(glyph, 11), tip, 26);
        b.Margin = new Thickness(3, 0, 0, 0);
        return b;
    }

    private static Path Tail(bool down)
    {
        var geometry = down
            ? Geometry.Parse("M0,0 L18,0 L9,10 Z")
            : Geometry.Parse("M0,10 L18,10 L9,0 Z");
        return new Path
        {
            Data = geometry,
            Width = 18,
            Height = 10,
            StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(160, 0, 0, 0),
            SnapsToDevicePixels = true,
            Visibility = down ? Visibility.Visible : Visibility.Collapsed,
            RenderTransform = new TranslateTransform(0, down ? -1 : 1),
        };
    }
}
