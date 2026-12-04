using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Luma.Core;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Luma.UI;

/// <summary>
/// The expanded, resizable translucent panel: full answers, conversation history, code,
/// follow-ups, Copy and Insert. Renders Markdown natively (never HTML).
/// </summary>
public sealed class ResultPanelWindow : Window
{
    private readonly TextBlock _title = new() { FontFamily = Theme.Display, FontSize = 17, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _subtitle = new() { FontFamily = Theme.Text, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _status = new() { FontFamily = Theme.Text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly FlowDocumentScrollViewer _viewer;
    private readonly TextBox _followUp;
    private readonly Button _send, _copy, _insert, _stop;
    private readonly Border _surface;
    private readonly WrapPanel _chips = new() { Margin = new Thickness(18, 2, 18, 0), Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _throttle;
    private Transcript _transcript;
    private int _renderedVersion = -1;
    private bool _backdrop;

    public ResultPanelWindow()
    {
        Title = "Luma";
        Width = 470;
        Height = 460;
        MinWidth = 380;
        MinHeight = 320;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        Topmost = true;
        FontFamily = Theme.Text;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Luma;component/Assets/luma.ico"));
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 52,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(12),
            UseAeroCaptionButtons = false,
        });

        _copy = Theme.TextButton("Copy", glyph: Theme.GlyphCopy, height: 32);
        _insert = Theme.TextButton("Insert", glyph: Theme.GlyphInsert, height: 32);
        _stop = Theme.TextButton("Stop", glyph: Theme.GlyphStop, height: 32);
        var close = Theme.RoundButton(Theme.Glyph(Theme.GlyphClose, 12), "Close (Esc)", 32);
        foreach (var b in new FrameworkElement[] { _stop, _insert, _copy, close })
        {
            b.Margin = new Thickness(6, 0, 0, 0);
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        }
        _copy.Click += (_, _) => CopyRequested?.Invoke();
        _insert.Click += (_, _) => InsertRequested?.Invoke();
        _stop.Click += (_, _) => StopRequested?.Invoke();
        close.Click += (_, _) => Hide();

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_title);
        titles.Children.Add(_subtitle);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(_stop);
        buttons.Children.Add(_insert);
        buttons.Children.Add(_copy);
        buttons.Children.Add(close);
        var header = new DockPanel { Margin = new Thickness(20, 12, 14, 8), LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(titles);

        _viewer = new FlowDocumentScrollViewer
        {
            IsSelectionEnabled = true,
            IsToolBarVisible = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0),
            Margin = new Thickness(20, 4, 10, 4),
            Focusable = true,
        };

        _followUp = new TextBox { Tag = "Ask a follow-up…", MinHeight = 38, AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, MaxHeight = 110 };
        _followUp.KeyDown += (_, e) => { if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { SendFollowUp(); e.Handled = true; } };
        _send = Theme.RoundButton(Theme.Glyph(Theme.GlyphSend, 13), "Send follow-up", 38);
        _send.Margin = new Thickness(8, 0, 0, 0);
        _send.Click += (_, _) => SendFollowUp();
        var input = new Grid { Margin = new Thickness(18, 6, 18, 6) };
        input.ColumnDefinitions.Add(new ColumnDefinition());
        input.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        input.Children.Add(_followUp);
        Grid.SetColumn(_send, 1);
        input.Children.Add(_send);

        _status.Margin = new Thickness(20, 0, 20, 12);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(header);
        Grid.SetRow(_viewer, 1);
        layout.Children.Add(_viewer);
        Grid.SetRow(_chips, 2);
        layout.Children.Add(_chips);
        Grid.SetRow(input, 3);
        layout.Children.Add(input);
        Grid.SetRow(_status, 4);
        layout.Children.Add(_status);

        _surface = new Border { Child = layout };
        Content = _surface;
        ApplyTheme();

        _throttle = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(110) };
        _throttle.Tick += (_, _) => Render();

        SourceInitialized += (_, _) => { _backdrop = Backdrop.Apply(this, Backdrop.Kind.Acrylic, !Theme.Light); ApplyTheme(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Hide(); e.Handled = true; } };
        Closing += (_, e) => { if (AllowClose) return; e.Cancel = true; Hide(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) { _throttle.Start(); Render(); } else _throttle.Stop(); };
    }

    public bool AllowClose { get; set; }

    public event Action CopyRequested;
    public event Action InsertRequested;
    public event Action StopRequested;
    public event Action<string> FollowUp;
    public event Action<string> ChipPicked;

    /// <summary>Guided mode: the actions Luma offers for the captured content.</summary>
    public void ShowChips(IEnumerable<(string Id, string Label)> chips)
    {
        _chips.Children.Clear();
        foreach (var (id, label) in chips)
        {
            var chip = Theme.TextButton(label, height: 30);
            chip.Margin = new Thickness(0, 0, 6, 6);
            chip.Padding = new Thickness(12, 0, 12, 0);
            var captured = id;
            chip.Click += (_, _) => ChipPicked?.Invoke(captured);
            _chips.Children.Add(chip);
        }
        _chips.Visibility = _chips.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void HideChips()
    {
        _chips.Children.Clear();
        _chips.Visibility = Visibility.Collapsed;
    }

    public void SetInputHint(string hint) => _followUp.Tag = string.IsNullOrWhiteSpace(hint) ? "Ask a follow-up…" : hint;

    public Transcript Bound => _transcript;

    public void ApplyTheme()
    {
        _surface.Background = Backdrop.WindowFill(_backdrop);
        _title.Foreground = Theme.Ink;
        _subtitle.Foreground = Theme.Muted;
        _status.Foreground = Theme.Faint;
        _viewer.Foreground = Theme.Ink;
        _renderedVersion = -1;
    }

    public void Bind(Transcript transcript, bool canInsert, bool canFollowUp)
    {
        _transcript = transcript;
        _insert.Visibility = canInsert ? Visibility.Visible : Visibility.Collapsed;
        _followUp.IsEnabled = canFollowUp;
        _send.IsEnabled = canFollowUp;
        _renderedVersion = -1;
        Render();
    }

    public void SetStatus(string text) => _status.Text = text ?? "";

    /// <summary>Opens next to Luma, inside the work area.</summary>
    public void ShowNear(Rect anchorPx, bool activate = true)
    {
        if (!IsVisible)
        {
            var monitor = Native.MonitorAt((int)(anchorPx.X + anchorPx.Width / 2), (int)(anchorPx.Y + anchorPx.Height / 2));
            var work = monitor.Work;
            var s = monitor.Scale;
            var w = Width * s;
            var h = Height * s;
            var x = anchorPx.X - w - 16 * s;
            if (x < work.Left) x = anchorPx.Right + 16 * s;
            x = Math.Clamp(x, work.Left + 8, Math.Max(work.Left + 8, work.Right - w - 8));
            var y = Math.Clamp(anchorPx.Bottom - h, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - h - 8));
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = x / s;
            Top = y / s;
            ShowActivated = activate;
            Show();
            ShowActivated = true;
        }
        if (!activate) return;
        Activate();
        _followUp.Focus();
    }

    private void SendFollowUp()
    {
        var text = _followUp.Text.Trim();
        if (text.Length == 0) return;
        _followUp.Text = "";
        FollowUp?.Invoke(text);
    }

    private void Render()
    {
        if (_transcript == null || !IsVisible || _transcript.Version == _renderedVersion) return;
        _renderedVersion = _transcript.Version;
        _title.Text = _transcript.Title;
        _subtitle.Text = _transcript.Subtitle;
        _subtitle.Visibility = string.IsNullOrWhiteSpace(_transcript.Subtitle) ? Visibility.Collapsed : Visibility.Visible;
        _stop.Visibility = _transcript.Streaming ? Visibility.Visible : Visibility.Collapsed;

        var scroller = FindScroller();
        var atBottom = scroller == null || scroller.VerticalOffset >= scroller.ScrollableHeight - 4;
        var offset = scroller?.VerticalOffset ?? 0;

        var doc = new FlowDocument { FontFamily = Theme.Text, FontSize = 14, Foreground = Theme.Ink, PagePadding = new Thickness(0, 0, 10, 10), LineHeight = 21 };
        if (!string.IsNullOrWhiteSpace(_transcript.SourcePreview))
        {
            doc.Blocks.Add(new Paragraph(new Run(_transcript.SourcePreview))
            {
                Foreground = Theme.Muted, FontSize = 12.5, Background = Theme.Hover, Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 14),
                BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
            });
        }
        foreach (var entry in _transcript.Entries)
        {
            var text = entry.Text.ToString();
            switch (entry.Role)
            {
                case "user":
                    doc.Blocks.Add(new Paragraph(new Run("You · " + text.Trim())) { Foreground = Theme.Muted, FontSize = 13, Margin = new Thickness(0, 10, 0, 6) });
                    break;
                case "status":
                    doc.Blocks.Add(new Paragraph(new Run(text)) { Foreground = Theme.Faint, FontStyle = FontStyles.Italic, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 6) });
                    break;
                default:
                    if (!string.IsNullOrWhiteSpace(entry.Label))
                        doc.Blocks.Add(new Paragraph(new Run(entry.Label.ToUpperInvariant())) { Foreground = Theme.Accent, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 4) });
                    Markdown.AppendTo(doc.Blocks, text + (entry.Done ? "" : " ▍"));
                    if (entry.Interrupted)
                        doc.Blocks.Add(new Paragraph(new Run("(interrupted)")) { Foreground = Theme.Faint, FontSize = 12 });
                    break;
            }
        }
        _viewer.Document = doc;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var s = FindScroller();
            if (s == null) return;
            if (atBottom) s.ScrollToEnd(); else s.ScrollToVerticalOffset(offset);
        });
    }

    private ScrollViewer FindScroller()
    {
        _viewer.ApplyTemplate();
        return _viewer.Template?.FindName("PART_ContentHost", _viewer) as ScrollViewer;
    }
}
