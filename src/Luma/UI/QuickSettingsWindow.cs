using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Luma.Core;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;

namespace Luma.UI;

/// <summary>
/// The small popover behind the gear under Luma: pause wandering, live size, mute, hide and an
/// explicit way into full settings. Anchored beside the pet inside its monitor's work area, and
/// dismissed by Esc, the close button or clicking anywhere else.
/// </summary>
public sealed class QuickSettingsWindow : Window
{
    private readonly Border _card;
    private readonly Slider _size;
    private readonly TextBlock _sizeValue = new() { FontFamily = Theme.Text, FontSize = 12, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center, MinWidth = 46, TextAlignment = TextAlignment.Right };
    private readonly System.Windows.Controls.Primitives.UniformGrid _presets = new() { Columns = 4, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _wander, _mute, _hide, _settings;
    private Func<Rect> _anchor;
    private bool _updating;
    private bool _closingByDeactivate;

    public QuickSettingsWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Luma quick settings";
        FontFamily = Theme.Text;
        UseLayoutRounding = true;

        var title = new TextBlock { Text = "Luma", FontFamily = Theme.Display, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Ink, VerticalAlignment = VerticalAlignment.Center };
        var close = Theme.RoundButton(Theme.Glyph(Theme.GlyphClose, 10), "Close quick settings (Esc)", 26);
        close.Click += (_, _) => Dismiss();
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(title);

        _wander = Row("\uE769", "Pause wandering");
        _wander.Click += (_, _) => WanderToggled?.Invoke();

        var sizeLabel = new TextBlock { Text = "Size", FontFamily = Theme.Text, FontSize = 12.5, Foreground = Theme.Ink, VerticalAlignment = VerticalAlignment.Center };
        _size = new Slider { Minimum = PetSettings.MinWidth, Maximum = PetSettings.MaxWidth, Width = 150, SmallChange = 2, LargeChange = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0), Focusable = true };
        System.Windows.Automation.AutomationProperties.SetName(_size, "Luma size");
        _size.ValueChanged += (_, e) =>
        {
            _sizeValue.Text = $"{Math.Round(e.NewValue)} px";
            if (!_updating) WidthPicked?.Invoke(Math.Round(e.NewValue));
        };
        var sizeRow = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 10, 0, 0) };
        DockPanel.SetDock(sizeLabel, Dock.Left);
        DockPanel.SetDock(_sizeValue, Dock.Right);
        sizeRow.Children.Add(sizeLabel);
        sizeRow.Children.Add(_sizeValue);
        sizeRow.Children.Add(_size);
        foreach (var (size, label, name) in new[] { (PetSize.ExtraSmall, "XS", "Extra small"), (PetSize.Small, "S", "Small"), (PetSize.Medium, "M", "Medium"), (PetSize.Large, "L", "Large") })
        {
            var chip = Theme.TextButton(label, height: 28);
            chip.Padding = new Thickness(0);
            chip.Margin = new Thickness(0, 0, size == PetSize.Large ? 0 : 5, 0);
            chip.FontSize = 12;
            chip.ToolTip = name;
            System.Windows.Automation.AutomationProperties.SetName(chip, name);
            var captured = size;
            chip.Click += (_, _) => PresetPicked?.Invoke(captured);
            _presets.Children.Add(chip);
        }

        _mute = Row(Theme.GlyphSpeaker, "Mute spoken replies");
        _mute.Click += (_, _) => MuteToggled?.Invoke();
        _hide = Row("\uE8F4", "Hide Luma (peek from the edge)");
        _hide.Click += (_, _) => HideRequested?.Invoke();
        _settings = Row(Theme.GlyphSettings, "Open full settings");
        _settings.Click += (_, _) => SettingsRequested?.Invoke();

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(_wander);
        stack.Children.Add(sizeRow);
        stack.Children.Add(_presets);
        stack.Children.Add(new Border { Height = 1, Background = Theme.Line, Margin = new Thickness(0, 10, 0, 6) });
        stack.Children.Add(_mute);
        stack.Children.Add(_hide);
        stack.Children.Add(new Border { Height = 1, Background = Theme.Line, Margin = new Thickness(0, 6, 0, 6) });
        stack.Children.Add(_settings);

        _card = new Border
        {
            Child = stack,
            Width = 300,
            Padding = new Thickness(12, 10, 12, 12),
            CornerRadius = new CornerRadius(16),
            Background = Theme.GlassStrong,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            Effect = Theme.SoftShadow(20, 0.36),
            Margin = new Thickness(14),
        };
        System.Windows.Automation.AutomationProperties.SetName(_card, "Luma quick settings");
        Content = _card;

        SourceInitialized += (_, _) => Native.MakeOverlay(this, clickThrough: false, noActivate: false);
        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => { if (IsVisible) { _closingByDeactivate = true; Dismiss(); } };
        SizeChanged += (_, _) => Reposition();
    }

    public event Action WanderToggled;
    public event Action<double> WidthPicked;
    public event Action<PetSize> PresetPicked;
    public event Action MuteToggled;
    public event Action HideRequested;
    public event Action SettingsRequested;
    public event Action Dismissed;

    public bool IsOpen => IsVisible;

    /// <summary>Screen rectangle (physical px) of the visible card, for the pet's hover region.</summary>
    public Rect? CardRectPx
    {
        get
        {
            if (!IsVisible) return null;
            var r = Native.WindowRectPx(this);
            return new Rect(r.Left, r.Top, r.Width, r.Height);
        }
    }

    public void Bind(bool wanderPaused, double width, bool muted)
    {
        _updating = true;
        _size.Value = Math.Clamp(width, PetSettings.MinWidth, PetSettings.MaxWidth);
        _sizeValue.Text = $"{Math.Round(_size.Value)} px";
        _updating = false;
        SetRow(_wander, wanderPaused ? "\uE768" : "\uE769", wanderPaused ? "Resume wandering" : "Pause wandering");
        SetRow(_mute, muted ? Theme.GlyphMute : Theme.GlyphSpeaker, muted ? "Unmute spoken replies" : "Mute spoken replies");
    }

    public void ShowBeside(Func<Rect> anchorPx)
    {
        _anchor = anchorPx;
        _closingByDeactivate = false;
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
            BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        }
        Reposition();
        Activate();
        _wander.Focus();
    }

    public void Dismiss()
    {
        if (!IsVisible) return;
        Hide();
        Dismissed?.Invoke();
    }

    /// <summary>Beside the pet on the roomier side, vertically centred on the crystal, inside the work area.</summary>
    public void Reposition()
    {
        if (!IsVisible || _anchor == null) return;
        var a = _anchor();
        if (a.Width <= 0) return;
        var rect = Native.WindowRectPx(this);
        double w = rect.Width, h = rect.Height;
        if (w <= 0 || h <= 0) return;
        var monitor = Native.MonitorAt((int)(a.X + a.Width / 2), (int)(a.Y + a.Height / 2));
        var work = monitor.Work;
        var s = monitor.Scale;
        var gap = -6 * s; // the card's own 14 px margin already separates it from Luma
        var x = a.Right + gap;
        if (x + w > work.Right) x = a.X - w - gap;
        var y = a.Y + a.Height / 2 - h / 2;
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));
        Native.SetWindowPos(Native.Handle(this), Native.HWND_TOPMOST, (int)Math.Round(x), (int)Math.Round(y), 0, 0, Native.SWP_NOSIZE);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        Dismiss();
        e.Handled = true;
    }

    private static Button Row(string glyph, string text)
    {
        var button = new Button { HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = Cursors.Hand, Height = 34, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 1, 0, 1) };
        button.SetResourceReference(StyleProperty, "Luma.QuickRow");
        SetRow(button, glyph, text);
        return button;
    }

    private static void SetRow(Button button, string glyph, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Theme.Glyph(glyph, 14);
        icon.Margin = new Thickness(0, 0, 10, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = text, FontFamily = Theme.Text, FontSize = 13, Foreground = Theme.Ink, VerticalAlignment = VerticalAlignment.Center });
        button.Content = row;
        button.ToolTip = null;
        System.Windows.Automation.AutomationProperties.SetName(button, text);
    }
}
