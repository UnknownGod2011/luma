using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using Luma.App;
using Luma.Core;
using Luma.Focus;
using Luma.Pet;
using Luma.Providers;
using Luma.Talk;
using Luma.UI;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Luma.Home;

/// <summary>Luma's app window: sidebar navigation, live Home, settings pages and onboarding.</summary>
public sealed partial class HomeWindow : Window
{
    private readonly LumaRuntime _rt;
    private readonly Grid _root = new();
    private readonly Border _surface = new();
    private readonly Grid _body = new();
    private readonly Border _sidebar = new();
    private readonly StackPanel _nav = new();
    private readonly ContentControl _host = new();
    private readonly TextBlock _saved = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, Margin = new Thickness(0, 0, 14, 0) };
    private readonly Dictionary<string, RadioButton> _navButtons = new();
    private string _page = "home";
    private Action _refresh;
    private bool _backdrop;
    private bool _onboarding;

    public static readonly (string Key, string Glyph, string Label)[] Pages =
    {
        ("home", "\uE80F", "Home"),
        ("study", "\uE7BE", "Study"),
        ("appearance", "\uE790", "Appearance"),
        ("voice", "\uE720", "Voice & Shortcuts"),
        ("ask", "\uE8BD", "Ask Luma"),
        ("focus", "\uE7E8", "Focus & Distractions"),
        ("keys", "\uE8D7", "Models & Keys"),
        ("kiro", "\uE943", "Kiro"),
        ("privacy", "\uE72E", "Privacy & Advanced"),
    };

    public HomeWindow(LumaRuntime runtime)
    {
        _rt = runtime;
        Title = "Luma";
        var work = SystemParameters.WorkArea; // DIPs of the primary work area
        Width = Math.Min(1180, work.Width - 48);
        Height = Math.Min(800, work.Height - 32);
        MinWidth = Math.Min(900, work.Width - 48);
        MinHeight = Math.Min(600, work.Height - 32);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Theme.Text;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Luma;component/Assets/luma.ico"));
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 46,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(12),
            UseAeroCaptionButtons = false,
        });

        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        _root.RowDefinitions.Add(new RowDefinition());
        _root.Children.Add(TitleBar());
        Grid.SetRow(_body, 1);
        _root.Children.Add(_body);
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(236) });
        _body.ColumnDefinitions.Add(new ColumnDefinition());
        BuildSidebar();
        _body.Children.Add(_sidebar);
        Grid.SetColumn(_host, 1);
        _body.Children.Add(_host);
        _surface.Child = _root;
        Content = _surface;

        SourceInitialized += (_, _) => { _backdrop = Backdrop.Apply(this, Backdrop.Kind.Mica, !Theme.Light); ApplyTheme(); };
        StateChanged += (_, _) => _root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        Closing += (_, e) =>
        {
            // Closing Home only hides it; Luma, focus accounting and Kiro jobs keep running.
            if (_rt.IsDisposed) return;
            e.Cancel = true;
            Hide();
        };
        _rt.FocusChanged += _ => Dispatcher.BeginInvoke(() => _refresh?.Invoke());
        _rt.StatusChanged += () => Dispatcher.BeginInvoke(() => _refresh?.Invoke());
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_onboarding && _page != "home") { Navigate("home"); e.Handled = true; }
        };
        ApplyTheme();
    }

    public string CurrentPage => _onboarding ? "onboarding" : _page;

    public void ApplyTheme()
    {
        _surface.Background = Backdrop.WindowFill(_backdrop);
        _sidebar.Background = Theme.Solid(Theme.Light ? System.Windows.Media.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : System.Windows.Media.Color.FromArgb(0x38, 0x00, 0x00, 0x00));
        _saved.Foreground = Theme.SuccessBrush;
    }

    public void Rebuild()
    {
        ApplyTheme();
        BuildSidebar();
        if (_onboarding) ShowOnboarding(_step); else Navigate(_page, force: true);
    }

    // ------------------------------------------------------------------ chrome

    private FrameworkElement TitleBar()
    {
        var bar = new DockPanel { LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_saved);
        foreach (var (glyph, tip, action) in new (string, string, Action)[]
                 {
                     ("\uE921", "Minimize", () => WindowState = WindowState.Minimized),
                     ("\uE922", "Maximize", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized),
                     ("\uE8BB", "Close (Luma keeps running)", Hide),
                 })
        {
            var b = new Button { Width = 46, Height = 46, Content = Theme.Glyph(glyph, 10, Theme.Muted), ToolTip = tip, Cursor = Cursors.Hand };
            b.Template = CaptionTemplate(glyph == "\uE8BB");
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => action();
            buttons.Children.Add(b);
        }
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new System.Windows.Controls.Image { Source = LumaAtlas.Instance.Frame(0, 0, false), Width = 22, Height = 24, Margin = new Thickness(0, 0, 9, 0) });
        title.Children.Add(Theme.Label("Luma", 13, Theme.Muted, FontWeights.SemiBold, wrap: false));
        bar.Children.Add(title);
        return bar;
    }

    private static ControlTemplate CaptionTemplate(bool close)
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.BackgroundProperty, System.Windows.Media.Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, close ? Theme.Solid(System.Windows.Media.Color.FromRgb(0xC4, 0x2B, 0x1C)) : Theme.Hover, "Bd"));
        template.Triggers.Add(hover);
        return template;
    }

    private void BuildSidebar()
    {
        _nav.Children.Clear();
        _navButtons.Clear();
        var stack = new DockPanel { Margin = new Thickness(14, 6, 14, 16), LastChildFill = false };
        foreach (var (key, glyph, label) in Pages)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = 15, Width = 26, VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock { Text = label, FontFamily = Theme.Text, VerticalAlignment = VerticalAlignment.Center });
            var radio = new RadioButton { Content = content, GroupName = "nav", IsChecked = key == _page };
            radio.SetResourceReference(StyleProperty, "Luma.Nav");
            System.Windows.Automation.AutomationProperties.SetName(radio, label);
            var captured = key;
            radio.Checked += (_, _) => { if (_page != captured || _onboarding) Navigate(captured); };
            _navButtons[key] = radio;
            _nav.Children.Add(radio);
        }
        DockPanel.SetDock(_nav, Dock.Top);
        stack.Children.Add(_nav);

        var footer = new StackPanel { Margin = new Thickness(0, 0, 0, 0) };
        var quit = Theme.TextButton("Quit Luma", glyph: "\uE7E8", height: 32);
        quit.HorizontalAlignment = HorizontalAlignment.Left;
        quit.Click += (_, _) => _rt.Quit(confirm: true);
        footer.Children.Add(quit);
        footer.Children.Add(new TextBlock { Text = $"Version {_rt.Version} · No account needed", FontSize = 11.5, Foreground = Theme.Faint, Margin = new Thickness(4, 10, 0, 0) });
        DockPanel.SetDock(footer, Dock.Bottom);
        stack.Children.Add(footer);
        _sidebar.Child = stack;
    }

    // ------------------------------------------------------------------ navigation

    public void Navigate(string page, bool force = false)
    {
        if (_onboarding && !force && page != "home") EndOnboardingLayout();
        if (_onboarding) EndOnboardingLayout();
        _page = page;
        if (_navButtons.TryGetValue(page, out var radio) && radio.IsChecked != true) radio.IsChecked = true;
        _refresh = null;
        _rt.StopMicTest();
        FrameworkElement content = page switch
        {
            "study" => StudyPage(),
            "appearance" => AppearancePage(),
            "voice" => VoicePage(),
            "ask" => AskPage(),
            "focus" => FocusPage(),
            "keys" => KeysPage(),
            "kiro" => KiroPage(),
            "privacy" => PrivacyPage(),
            _ => HomePage(),
        };
        Show(content);
    }

    private void Show(FrameworkElement content)
    {
        content.Opacity = 0;
        var shift = new TranslateTransform(0, 10);
        content.RenderTransform = shift;
        _host.Content = content;
        if (_rt.Store.Current.Pet.ReducedMotion) { content.Opacity = 1; shift.Y = 0; return; }
        content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void Saved()
    {
        _saved.Text = "Saved";
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1300))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1700))));
        _saved.BeginAnimation(OpacityProperty, fade);
    }

    private void Save(string area, Action<LumaSettings> change)
    {
        _rt.Store.Update(area, change);
        Saved();
    }

    private static ScrollViewer Page(string title, string intro, params UIElement[] cards)
    {
        var stack = new StackPanel { Margin = new Thickness(36, 18, 36, 36), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        stack.Children.Add(Kit.Title(title));
        if (!string.IsNullOrWhiteSpace(intro))
        {
            var body = Kit.Body(intro, Theme.Muted, 13.5);
            body.Margin = new Thickness(0, 6, 0, 20);
            body.MaxWidth = 700;
            body.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(body);
        }
        foreach (var card in cards.Where(c => c != null)) stack.Children.Add(card);
        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    }

    private static Border Section(string heading, string description, params UIElement[] rows)
    {
        var stack = new StackPanel();
        stack.Children.Add(Kit.Heading(heading));
        if (!string.IsNullOrWhiteSpace(description))
        {
            var d = Kit.Body(description);
            d.Margin = new Thickness(0, 4, 0, 6);
            stack.Children.Add(d);
        }
        var first = true;
        foreach (var row in rows.Where(r => r != null))
        {
            if (!first && row is Grid) stack.Children.Add(Kit.Divider());
            stack.Children.Add(row);
            first = false;
        }
        return Kit.Card(stack, 20);
    }

    // ------------------------------------------------------------------ Home

    private HomeStage _homeStage;

    private FrameworkElement HomePage()
    {
        var grid = new Grid { Margin = new Thickness(24, 6, 24, 22) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(344) });

        // Left: greeting, live stage, actions.
        var left = new Grid { Margin = new Thickness(0, 0, 18, 0) };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition());
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var greeting = Kit.Title(Greeting());
        var mood = Kit.Body("", Theme.Muted, 14);
        mood.Margin = new Thickness(0, 4, 0, 14);
        var head = new StackPanel();
        head.Children.Add(greeting);
        head.Children.Add(mood);
        left.Children.Add(head);

        _homeStage = new HomeStage(_rt.Store.Current.Pet.Width * 1.75 > 200 ? 220 : 205);
        var glowPill = Kit.Pill("", Theme.Ink, Theme.Glass, "\uE945");
        glowPill.Margin = new Thickness(16);
        glowPill.VerticalAlignment = VerticalAlignment.Top;
        var previewPill = Kit.Pill("Preview — not your real focus progress", Theme.LavenderBrush, Theme.Glass, "\uE7B3");
        previewPill.Margin = new Thickness(16);
        previewPill.HorizontalAlignment = HorizontalAlignment.Right;
        previewPill.VerticalAlignment = VerticalAlignment.Top;
        var stageHost = new Grid();
        stageHost.Children.Add(_homeStage);
        stageHost.Children.Add(glowPill);
        stageHost.Children.Add(previewPill);
        Grid.SetRow(stageHost, 1);
        left.Children.Add(stageHost);

        var talk = Theme.TextButton("Talk to Jarvis", primary: true, glyph: Theme.GlyphMic, height: 40);
        var ask = Theme.TextButton("Ask Luma", glyph: "\uE8BD", height: 40);
        var study = Theme.TextButton("Start Study", glyph: "\uE7E8", height: 40);
        var preview = Theme.TextButton("Preview the haunting", glyph: "\uE7B3", height: 40);
        talk.Click += (_, _) => _rt.StartTalk();
        ask.Click += (_, _) => _rt.StartAskFromHome();
        study.Click += (_, _) => { _rt.StudyPrimaryAction(); Keyboard.ClearFocus(); };
        preview.Click += (_, _) => _rt.Focus.StartPreview();
        var actions = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        foreach (var b in new[] { talk, ask, study, preview }) { b.Margin = new Thickness(0, 0, 10, 8); actions.Children.Add(b); }
        Grid.SetRow(actions, 2);
        left.Children.Add(actions);
        grid.Children.Add(left);

        // Right: glow, study, drain causes, assistant readiness, Kiro.
        var glowValue = new TextBlock { FontFamily = Theme.Display, FontSize = 40, FontWeight = FontWeights.SemiBold, Foreground = Theme.Ink };
        var glowTrend = Kit.Body("");
        var meterFill = new Border { CornerRadius = new CornerRadius(4), Height = 8, HorizontalAlignment = HorizontalAlignment.Left };
        var meter = new Grid { Height = 8, Margin = new Thickness(0, 10, 0, 8) };
        meter.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = Theme.Hover });
        meter.Children.Add(meterFill);
        var glowCard = Kit.Card(Kit.VStack(0, Kit.Caption("LUMA'S GLOW"), glowValue, meter, glowTrend), 18);

        var studyTitle = Kit.Heading("Study");
        var studyText = Kit.Body("");
        var studyFill = new Border { CornerRadius = new CornerRadius(3), Height = 6, HorizontalAlignment = HorizontalAlignment.Left, Background = Theme.Accent };
        var studyBar = new Grid { Height = 6, Margin = new Thickness(0, 10, 0, 6) };
        studyBar.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Theme.Hover });
        studyBar.Children.Add(studyFill);
        var studyNote = Kit.Caption("");
        var studyEnd = Theme.TextButton("End Study", glyph: "\uE71A", height: 32);
        studyEnd.Click += (_, _) => { _rt.EndStudy(); Keyboard.ClearFocus(); };
        var studyHistory = Theme.TextButton("Study history", glyph: "\uE7BE", height: 32);
        studyHistory.Click += (_, _) => Navigate("study");
        var studyButtons = Kit.HStack(8, studyEnd, studyHistory);
        studyButtons.Margin = new Thickness(0, 8, 0, 0);
        var studyCard = Kit.Card(Kit.VStack(4, studyTitle, studyText, studyBar, studyNote, studyButtons), 18);

        var causes = new StackPanel();
        var causesCard = Kit.Card(Kit.VStack(6, Kit.Heading("What's draining Luma"), causes), 18);

        var assistant = new StackPanel();
        var assistantCard = Kit.Card(Kit.VStack(6, Kit.Heading("Assistant"), assistant), 18);

        var kiroLine = Kit.Body("");
        var kiroCard = Kit.Card(Kit.VStack(6, Kit.Heading("Kiro"), kiroLine), 18);

        var right = new StackPanel();
        foreach (var card in new UIElement[] { glowCard, studyCard, causesCard, assistantCard, kiroCard }) right.Children.Add(card);
        var rightScroll = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        Grid.SetColumn(rightScroll, 1);
        grid.Children.Add(rightScroll);

        void Refresh()
        {
            var f = _rt.Focus.Snapshot;
            if (f == null) return;
            var pet = _rt.Store.Current.Pet;
            _homeStage.SetFocus(f.DisplayEnergy, f.DisplayDraining, f.DisplayRestoring, f.StudyActive && !f.Preview, Math.Max(1, f.Causes.Count), pet.ReducedMotion, pet.Effects);
            _homeStage.SetActivity(_rt.PetActivity);
            var e = f.DisplayEnergy;
            glowValue.Text = $"{Math.Round(e)}%";
            ((TextBlock)((StackPanel)glowPill.Child).Children[1]).Text = $"Glow {Math.Round(e)}%  ·  {f.Mood}";
            previewPill.Visibility = f.Preview ? Visibility.Visible : Visibility.Collapsed;
            meterFill.Width = Math.Max(0, meter.ActualWidth * e / 100);
            meterFill.Background = new LinearGradientBrush(System.Windows.Media.Color.FromRgb(0x8C, 0x95, 0xA3), Theme.Ice, 0) { Opacity = 0.95 };
            glowTrend.Text = f.Preview ? "Showing an accelerated preview. Your saved glow is unchanged."
                : f.Trend switch
                {
                    EnergyTrend.Draining => $"Draining while {f.CauseText} {(f.Causes.Count == 1 ? "is" : "are")} open. Full drain takes {_rt.Store.Current.Focus.FullDrainMinutes} min.",
                    EnergyTrend.Restoring => "Restoring at the same pace it was lost — keep studying.",
                    EnergyTrend.Frozen => "Paused: " + f.BrowserNote,
                    EnergyTrend.Paused => f.MonitoringEnabled ? "Paused while your PC is locked or asleep." : "Focus monitoring is off.",
                    _ => e >= 100 ? "Fully bright. Distractions would slowly drain it." : "Holding steady. Start Study to restore the glow.",
                };
            mood.Text = f.Preview ? "Watch what distractions do to Luma — then how focus brings it back."
                : f.Trend == EnergyTrend.Draining ? $"{f.Mood}. The ghosts are feeding on {f.CauseText}."
                : f.StudyPaused ? $"{f.Mood}. Study is paused — resume it when you're ready."
                : $"{f.Mood}. {(e >= 100 ? "Luma is fully glowing." : "Study mode restores its colour gradually.")}";

            studyText.Text = f.Studying
                ? $"{Math.Floor(f.StudyQualifiedSeconds / 60)} of {Math.Round(f.StudyTargetSeconds / 60)} focused minutes"
                : $"Today: {Minutes(_rt.Focus.History.TodaySummary().FocusedSeconds)} focused. Sessions are {_rt.Store.Current.Focus.StudyMinutes} minutes; only distraction-free time counts.";
            studyFill.Width = f.Studying && f.StudyTargetSeconds > 0 ? Math.Max(0, studyBar.ActualWidth * Math.Min(1, f.StudyQualifiedSeconds / f.StudyTargetSeconds)) : 0;
            studyBar.Visibility = f.Studying ? Visibility.Visible : Visibility.Collapsed;
            studyNote.Text = f.Studying ? f.StudyNote : "";
            SetButtonText(study, !f.Studying ? "Start Study" : f.StudyPaused ? "Resume Study" : "Pause Study");
            studyEnd.Visibility = f.Studying ? Visibility.Visible : Visibility.Collapsed;

            causes.Children.Clear();
            if (!f.MonitoringEnabled) causes.Children.Add(Kit.Body("Monitoring is off, so nothing is checked."));
            else if (f.Causes.Count == 0) causes.Children.Add(Kit.Body("Nothing right now. Luma is safe from the ghosts."));
            foreach (var c in f.Causes)
                causes.Children.Add(Kit.Pill(c.Kind == "site" ? $"{c.Display} · {c.Count} tab{(c.Count == 1 ? "" : "s")}" : $"{c.Display} · {c.Count} window{(c.Count == 1 ? "" : "s")}", Theme.LavenderBrush, Theme.Hover, c.Kind == "site" ? "\uE774" : "\uE7C4"));
            if (!string.IsNullOrWhiteSpace(f.BrowserNote)) causes.Children.Add(Kit.Caption(f.BrowserNote));
            else if (_rt.Store.Current.Focus.Sites.Count > 0)
                causes.Children.Add(Kit.Caption(f.HelperConnected ? "Browser Helper connected: open tabs are checked locally." : "Install the Luma Browser Helper to check open tabs (Ask Luma page)."));

            assistant.Children.Clear();
            var gemini = _rt.Hub.Readiness(ProviderId.Gemini);
            assistant.Children.Add(Kit.Body($"Gemini: {gemini.Summary}" + (gemini.Keys > 0 ? $" · {gemini.Usable} of {gemini.Keys} keys usable" : "")));
            assistant.Children.Add(Kit.Caption($"Voice model: {_rt.Voice.ActiveModel ?? _rt.Store.Current.Voice.LiveModel}"));
            assistant.Children.Add(Kit.Caption($"Talk: {HotkeyText(_rt.TalkHotkey)}   ·   Ask: {HotkeyText(_rt.AskHotkey)}"));
            SetButtonText(talk, _rt.Voice.Active ? "Stop talking" : "Talk to Jarvis");
            kiroLine.Text = _rt.KiroSummary;
        }

        _refresh = Refresh;
        meter.SizeChanged += (_, _) => Refresh();
        studyBar.SizeChanged += (_, _) => Refresh();
        _homeStage.Loaded += (_, _) => Refresh();
        _homeStage.Clicked += () => { if (_rt.Focus.Snapshot?.DisplayEnergy < 20) _homeStage.Say("I feel so faint… close the distractions and start Study?"); };
        return grid;
    }

    internal static string HotkeyText(HotkeyState state) => state == null ? "—"
        : state.Active == null ? $"unavailable ({state.Error})"
        : state.Active != state.Requested ? $"{state.Active} ({state.Requested} was taken)"
        : state.Active;

    private static void SetButtonText(Button button, string text)
    {
        if (button.Content is StackPanel stack && stack.Children.OfType<TextBlock>().LastOrDefault() is { } label) label.Text = text;
        System.Windows.Automation.AutomationProperties.SetName(button, text);
    }

    private static string Greeting()
    {
        var hour = DateTime.Now.Hour;
        return hour < 5 ? "Up late?" : hour < 12 ? "Good morning" : hour < 17 ? "Good afternoon" : "Good evening";
    }
}
