using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using KeyboardWtf;
using KeyboardWtf.Models;
using KeyboardWtf.Services;
using KeyboardWtf.Services.BrowserAutomationV2;
using Luma.Ask;
using Luma.Core;
using Luma.Effects;
using Luma.Focus;
using Luma.Home;
using Luma.Pet;
using Luma.Providers;
using Luma.Talk;
using Luma.UI;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace Luma.App;

public sealed record HotkeyState(string Requested, string Active, string Error);

/// <summary>
/// Composition root and the only owner of lifecycles. UI surfaces raise intents here; this
/// class starts/stops the voice session, Ask requests, focus accounting and Kiro jobs, each
/// independently (ending voice or closing a surface never cancels a Kiro job).
/// </summary>
public sealed partial class LumaRuntime : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly CancellationTokenSource _lifetime = new();
    private WinForms.NotifyIcon _tray;
    private WinForms.ToolStripMenuItem _studyItem, _studyEndItem, _petItem;
    private readonly HotkeyService _hotkeys = new();
    private readonly MicMeter _micMeter = new();

    // Reused keyboard.wtf engine
    private readonly SettingsService _engineSettings = new();
    private NotificationService _notifications;
    private IntentMemoryService _memory;
    private JarvisActionHistoryService _history;
    private LearnedMappingService _mappings;
    private BrowserHelperBridge _bridge;
    private BrowserAutomationCoordinator _browserAutomation;
    private JarvisTimerService _timers;
    private JarvisAutomationService _automation;
    private JarvisToolRouter _router;
    private GeminiLiveConversationService _live;

    private HomeWindow _home;
    private EffectsWindow _effects;
    private DistractionMonitor _monitor;

    public LumaRuntime(Dispatcher ui)
    {
        _ui = ui;
        Store = new SettingsStore();
    }

    public string Version { get; } = typeof(LumaRuntime).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    public SettingsStore Store { get; }
    public KeyVault Vault { get; private set; }
    public ProviderHub Hub { get; private set; }
    public FocusEngine Focus { get; private set; }
    public VoiceController Voice { get; private set; }
    public AskController Ask { get; private set; }
    public PetWindow Pet { get; private set; }
    public HotkeyState TalkHotkey { get; private set; }
    public HotkeyState AskHotkey { get; private set; }
    public bool IsDisposed { get; private set; }
    public CancellationToken Lifetime => _lifetime.Token;
    public PetState PetActivity { get; private set; } = PetState.Idle;
    public bool HelperConnected => _monitor?.HelperConnected == true;
    public string HelperFolder => Path.Combine(AppContext.BaseDirectory, "browser-helper");
    public bool MicTestRunning => _micMeter.Running;

    public event Action StatusChanged;
    public event Action<FocusSnapshot> FocusChanged;

    public void Dispatch(Action action) => _ui.BeginInvoke(action);

    // ------------------------------------------------------------------ startup

    public void Start(string command)
    {
        Store.Load();
        Log.Info($"Luma {Version} starting on Windows {Environment.OSVersion.Version}");
        Theme.Light = Store.Current.Theme == ThemeChoice.Light;
        Theme.HighContrast = Store.Current.HighContrast;
        var resources = System.Windows.Application.Current.Resources;
        resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Luma;component/UI/Controls.xaml", UriKind.Absolute) });
        Kit.ApplyResources(resources);

        Vault = new KeyVault();
        Hub = new ProviderHub(Store, Vault);
        foreach (var p in Enum.GetValues<ProviderId>()) Hub.SyncScope(p);
        Hub.Changed += () => Dispatch(RaiseStatus);

        CreateTray();
        StartEngine();

        _monitor = new DistractionMonitor();
        Focus = new FocusEngine(Store, _monitor, _ui);
        Focus.Changed += OnFocusChanged;
        Focus.DrainStarted += OnDrainStarted;
        Focus.StudyCompleted += OnStudyCompleted;

        Ask = new AskController(Store, Hub, _ui, CaptureHidingLuma);
        Voice = new VoiceController(_live, _router, Hub, Store, _ui);

        Pet = new PetWindow(Store);
        Pet.TalkRequested += StartTalk;
        // The pet window never activates, so the app that owns the selection is still in front here.
        Pet.AskRequested += () => StartAsk(Native.GetForegroundWindow());
        Pet.MuteToggled += () => ToggleMute(notify: true);
        Pet.QuickSettingsRequested += ToggleQuickSettings;
        Pet.ContextMenuRequested += () => _tray.ContextMenuStrip.Show(WinForms.Cursor.Position);
        Pet.PeekEndedByDrag += () => { _effects?.SetPetVisible(true); UpdatePetMenu(); RaiseStatus(); };
        Pet.SetMuted(!Store.Current.Voice.SpeakReplies);
        _effects = new EffectsWindow { Enabled = Store.Current.Pet.Effects };
        _effects.Attach(() => Pet.SpriteRectPx, () => Pet.IsShownOnDesktop ? Native.Handle(Pet) : IntPtr.Zero);
        Pet.Moved += () => { _effects.Follow(); RepositionSurfaces(); _quick?.Reposition(); };
        CreateQuickSettings();

        CreateSurfaces();
        WireVoice();
        WireAsk();
        StartKiro();

        Store.Changed += OnSettingsChanged;
        ApplyHotkeys();
        RegisterNativeHost();
        SyncStartup();
        Focus.Start();

        if (!Store.Current.OnboardingCompleted)
        {
            OpenHome(onboarding: true);
        }
        else
        {
            ShowPetOnDesktop(entrance: command != "--startup");
            if (command is "--show") OpenHome();
        }
        Log.Info("Luma ready");
    }

    private void StartEngine()
    {
        _notifications = new NotificationService(_tray);
        NotificationService.Route = (title, message, level) => Dispatch(() => OnEngineNotice(title, message, level));
        _engineSettings.Attach(Store.Current.Engine, () => Store.Touch("engine"));
        GeminiLiveConversationService.OutputDevice = Store.Current.Voice.OutputDevice;
        _memory = new IntentMemoryService();
        _memory.Load();
        _history = new JarvisActionHistoryService();
        _history.Load();
        _mappings = new LearnedMappingService();
        _mappings.Load();
        _live = new GeminiLiveConversationService(_notifications, _engineSettings, _memory);
        _bridge = new BrowserHelperBridge { LumaMessageHandler = OnHelperMessage };
        _bridge.Start();
        BrowserAutomationCoordinator.OpenConsentSettings = () => Dispatch(() => OpenHome("privacy"));
        _browserAutomation = new BrowserAutomationCoordinator(_engineSettings, _notifications, _bridge, new BrowserAutomationPlanner());
        _timers = new JarvisTimerService(_notifications, _history);
        _browserAutomation.AnnouncementRequested += a => Dispatch(() => _ = AnnounceAsync(a));
        _timers.AnnouncementRequested += a => Dispatch(() => _ = AnnounceAsync(a));
        _automation = new JarvisAutomationService(_notifications, _engineSettings, _history, _mappings, () => Dispatch(() => OpenHome()), _timers);
        _router = new JarvisToolRouter(_notifications, _automation, _history, _browserAutomation) { HostTools = HostToolAsync };
        _live.SetToolExecutor(_router.ExecuteJarvisToolAsync);
        _live.SetUserTranscriptObserver(_router.ObserveJarvisTranscript);
        // keyboard.wtf behaviour kept: ending a conversation cancels its browser-automation task.
        // Kiro jobs are separate and are not touched here.
        _live.SetSessionEndingObserver(() => _browserAutomation.CancelAsync("Jarvis conversation ended"));
    }

    private void RegisterNativeHost()
    {
        try
        {
            new BrowserNativeHostInstaller().Register(Environment.ProcessPath!);
            Log.Info("Luma Browser Helper native host registered for Chrome and Edge");
        }
        catch (Exception ex) { Log.Warn("Native host registration failed: " + ex.GetType().Name); }
    }

    // ------------------------------------------------------------------ tray

    private void CreateTray()
    {
        _tray = new WinForms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = "Luma",
            Visible = true,
        };
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open Luma", null, (_, _) => Dispatch(() => OpenHome()));
        menu.Items.Add("Talk to Jarvis", null, (_, _) => Dispatch(StartTalk));
        menu.Items.Add("Ask Luma (snip)", null, (_, _) => Dispatch(() => StartAsk(IntPtr.Zero)));
        _studyItem = new WinForms.ToolStripMenuItem("Start Study", null, (_, _) => Dispatch(StudyPrimaryAction));
        menu.Items.Add(_studyItem);
        _studyEndItem = new WinForms.ToolStripMenuItem("End Study", null, (_, _) => Dispatch(EndStudy)) { Visible = false };
        menu.Items.Add(_studyEndItem);
        _petItem = new WinForms.ToolStripMenuItem("Hide Luma", null, (_, _) => Dispatch(() => SetPetVisible(Store.Current.Pet.Peeking)));
        menu.Items.Add(_petItem);
        menu.Items.Add("Show last answer", null, (_, _) => Dispatch(ShowLastAnswer));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quit Luma", null, (_, _) => Dispatch(() => Quit(confirm: true)));
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => Dispatch(() => OpenHome());
    }

    // ------------------------------------------------------------------ public intents

    public void HandleActivation(string command)
    {
        switch (command)
        {
            case "--talk": StartTalk(); break;
            case "--ask": StartAsk(Native.GetForegroundWindow()); break;
            case "--startup": break;
            case "--quit": Log.Info("Quit requested by the installer"); Quit(confirm: false); break;
            default: OpenHome(); break;
        }
    }

    public void OpenHome(string page = null, bool onboarding = false)
    {
        _home ??= new HomeWindow(this);
        if (onboarding || !Store.Current.OnboardingCompleted) _home.ShowOnboarding(Store.Current.OnboardingStep);
        else _home.Navigate(page ?? (_home.CurrentPage == "onboarding" ? "home" : _home.CurrentPage ?? "home"), force: true);
        if (!_home.IsVisible) _home.Show();
        if (_home.WindowState == WindowState.Minimized) _home.WindowState = WindowState.Normal;
        _home.Activate();
    }

    public void CompleteOnboarding()
    {
        Store.Update("onboarding", s => { s.OnboardingCompleted = true; s.OnboardingStep = 0; s.Pet.Visible = true; s.Pet.Peeking = false; });
        ShowPetOnDesktop(entrance: true);
        Notice("Hi!", "I'm here now. Hover just below me for my buttons.", "done", 7000);
    }

    public void StartTalk()
    {
        _quick?.Dismiss();
        if (Voice.Active) { _ = Voice.StopAsync(); return; }
        if (!Hub.HasUsableKey(ProviderId.Gemini))
        {
            Notice("Jarvis needs a Gemini key", "Add your Gemini API key in Models & Keys, then press Talk again.", "error", 8000);
            OpenHome("keys");
            return;
        }
        Pet?.Attend();
        BeginVoiceSurface();
        _ = Voice.StartAsync(microphone: true);
    }

    public void StartAsk(IntPtr foreground)
    {
        _quick?.Dismiss();
        Pet?.Attend();
        BeginAskSurface();
        _ = Ask.RunAsync(foreground);
    }

    public void StartAskFromHome()
    {
        _home?.Hide();
        StartAsk(IntPtr.Zero);
    }

    // Study has its own lifecycle: it starts, pauses, resumes and ends only through these explicit
    // actions (or by completing its session). No bubble, voice session or window can end it.
    public void StartStudy()
    {
        if (Focus.Snapshot?.Studying == true) { ResumeStudy(); return; }
        Focus.StartStudy(); // silent: Luma's calm study glow is the only indicator
        RaiseStatus();
    }

    public void PauseStudy()
    {
        Focus.PauseStudy();
        RaiseStatus();
    }

    public void ResumeStudy()
    {
        Focus.ResumeStudy();
        RaiseStatus();
    }

    public void EndStudy()
    {
        Focus.EndStudy();
        RaiseStatus();
    }

    /// <summary>Start when idle, otherwise pause or resume. Never ends a session.</summary>
    public void StudyPrimaryAction()
    {
        var f = Focus.Snapshot;
        if (f?.Studying != true) StartStudy();
        else if (f.StudyPaused) ResumeStudy();
        else PauseStudy();
    }

    public void ToggleMute(bool notify)
    {
        var speak = !Store.Current.Voice.SpeakReplies;
        Store.Update("voice", s => s.Voice.SpeakReplies = speak);
        ApplyMute();
        if (notify) Notice(speak ? "Voice on" : "Voice muted", speak ? "I'll speak my replies again." : "I'll answer in text only. The microphone still works.", "info", 2600);
    }

    public void ApplyMute()
    {
        Voice?.ApplyMute();
        Pet?.SetMuted(!Store.Current.Voice.SpeakReplies);
        RaiseStatus();
    }

    /// <summary>
    /// Hide Luma = tuck it behind the nearest side edge with a small part peeking out (never a dot,
    /// never gone). Show Luma = back to where it stood. Dragging the peeking part out also shows it.
    /// </summary>
    public void SetPetVisible(bool visible)
    {
        if (Pet == null) return;
        _quick?.Dismiss();
        if (!Pet.IsVisible) Pet.Start();
        if (visible)
        {
            Pet.EndPeek(restorePosition: true);
            _effects?.SetPetVisible(true);
        }
        else
        {
            _bubble?.FadeAway();
            Pet.BeginPeek();
            _effects?.SetPetVisible(false);
        }
        UpdatePetMenu();
        RaiseStatus();
    }

    private void UpdatePetMenu()
    {
        if (_petItem != null) _petItem.Text = Store.Current.Pet.Peeking ? "Show Luma" : "Hide Luma";
    }

    private void ShowPetOnDesktop(bool entrance)
    {
        if (Pet == null) return;
        if (!Store.Current.Pet.Visible) Store.Update("pet", s => s.Pet.Visible = true);
        if (!Pet.IsVisible) Pet.Start();
        _effects.SetPetVisible(!Store.Current.Pet.Peeking);
        if (entrance && !Store.Current.Pet.Peeking) Pet.Play(PetAction.Wave);
        UpdatePetMenu();
    }

    // ------------------------------------------------------------------ quick settings (gear)

    private QuickSettingsWindow _quick;

    private void CreateQuickSettings()
    {
        _quick = new QuickSettingsWindow();
        Pet.HoverExtension = () => _quick.CardRectPx;
        _quick.WanderToggled += () =>
        {
            Store.Update("pet", s => s.Pet.WanderPaused = !s.Pet.WanderPaused);
            BindQuick();
        };
        _quick.WidthPicked += width =>
        {
            Store.Update("pet", s => { s.Pet.CustomWidth = width; s.Pet.SizeChosen = true; s.Pet.Size = NearestPreset(width); });
            ApplyPetSettings();
        };
        _quick.PresetPicked += size =>
        {
            Store.Update("pet", s => { s.Pet.Size = size; s.Pet.CustomWidth = 0; s.Pet.SizeChosen = true; });
            ApplyPetSettings();
            BindQuick();
        };
        _quick.MuteToggled += () => { ToggleMute(notify: false); BindQuick(); };
        _quick.HideRequested += () => SetPetVisible(false);
        _quick.SettingsRequested += () => { _quick.Dismiss(); OpenHome("appearance"); };
        _quick.Dismissed += () => Pet?.Attend();
    }

    private void BindQuick() => _quick?.Bind(Store.Current.Pet.WanderPaused, Store.Current.Pet.Width, !Store.Current.Voice.SpeakReplies);

    public void ToggleQuickSettings()
    {
        if (_quick == null || Pet == null) return;
        if (_quick.IsOpen) { _quick.Dismiss(); return; }
        BindQuick();
        _quick.ShowBeside(() => Pet.AnchorRectPx);
    }

    internal static PetSize NearestPreset(double width) =>
        new[] { PetSize.ExtraSmall, PetSize.Small, PetSize.Medium, PetSize.Large }.OrderBy(p => Math.Abs(PetSettings.PresetWidth(p) - width)).First();

    public void ApplyPetSettings()
    {
        Pet?.ApplySize();
        if (_effects != null)
        {
            _effects.Enabled = Store.Current.Pet.Effects;
            _effects.Follow();
        }
        if (_bubble != null) _bubble.ReducedMotion = Store.Current.Pet.ReducedMotion;
        if (Focus?.Snapshot != null) OnFocusChanged(Focus.Snapshot);
    }

    public void ApplyTheme()
    {
        Theme.Light = Store.Current.Theme == ThemeChoice.Light;
        Theme.HighContrast = Store.Current.HighContrast;
        Kit.ApplyResources(System.Windows.Application.Current.Resources);
        _bubble?.ApplyTheme();
        _panel?.ApplyTheme();
        _home?.Rebuild();
    }

    public void EngineSettingsChanged()
    {
        _engineSettings.Attach(Store.Current.Engine, () => Store.Touch("engine"));
        GeminiLiveConversationService.OutputDevice = Store.Current.Voice.OutputDevice;
    }

    public void SetBrowserAutomation(bool enabled)
    {
        _engineSettings.SaveBrowserAutomationConsent(enabled);
        _engineSettings.SaveBrowserAutomationEnabled(enabled);
    }

    public IReadOnlyList<RunningApp> RunningApps() => _monitor.RunningApps();

    public bool StartMicTest(Action<double> level)
    {
        _micMeter.Level -= OnMicLevel;
        _micLevel = level;
        _micMeter.Level += OnMicLevel;
        return _micMeter.Start(Store.Current.Engine.MicrophoneDevice);
    }

    private Action<double> _micLevel;
    private void OnMicLevel(double v) => _micLevel?.Invoke(v);

    public void StopMicTest()
    {
        _micMeter.Stop();
        _micLevel = null;
    }

    public async Task<(int Added, int Working, string Message)> AddKeysAsync(ProviderId provider, IReadOnlyList<string> lines)
    {
        var existing = Store.Current.Provider(provider).Keys.Select(k => Vault.Read(provider, k.Id)).Where(s => s != null).ToHashSet(StringComparer.Ordinal);
        var ids = new List<string>();
        int duplicates = 0, invalid = 0;
        var n = Store.Current.Provider(provider).Keys.Count;
        foreach (var line in lines)
        {
            var key = line.Trim().Trim('"', '\'');
            if (key.Length < 12 || key.Any(char.IsWhiteSpace)) { invalid++; continue; }
            if (!existing.Add(key)) { duplicates++; continue; }
            ids.Add(Hub.AddKey(provider, $"{ProviderNames.Display(provider)} key {++n}", key));
        }
        var results = await Task.WhenAll(ids.Select(id => Hub.TestKeyAsync(provider, id, Lifetime)));
        var working = results.Count(r => r.Ok);
        var failed = results.Where(r => !r.Ok).Select(r => r.Message).FirstOrDefault();
        if (provider == ProviderId.Gemini)
        {
            var live = results.SelectMany(r => r.LiveModels).Distinct().ToList();
            if (live.Count > 0) Log.Info("Live models available to the keys: " + string.Join(", ", live));
            LiveModelsSeen = live;
        }
        RaiseStatus();
        var parts = new List<string> { $"Added {ids.Count} key{(ids.Count == 1 ? "" : "s")}", $"{working} working" };
        if (results.Length - working > 0) parts.Add($"{results.Length - working} not working ({failed})");
        if (duplicates > 0) parts.Add($"{duplicates} already saved");
        if (invalid > 0) parts.Add($"{invalid} didn't look like keys");
        return (ids.Count, working, string.Join(" · ", parts) + ".");
    }

    public IReadOnlyList<string> LiveModelsSeen { get; private set; } = Array.Empty<string>();

    public async Task<string> TestAllKeysAsync(ProviderId provider)
    {
        var keys = Store.Current.Provider(provider).Keys.Where(k => k.Enabled).ToList();
        if (keys.Count == 0) return "No keys to test.";
        var results = await Task.WhenAll(keys.Select(k => Hub.TestKeyAsync(provider, k.Id, Lifetime)));
        RaiseStatus();
        return $"{results.Count(r => r.Ok)} of {results.Length} keys working.";
    }

    public void DeleteAllKeys()
    {
        foreach (var p in Enum.GetValues<ProviderId>())
            foreach (var k in Store.Current.Provider(p).Keys.ToList()) Hub.RemoveKey(p, k.Id);
        RaiseStatus();
    }

    public void ResetSettings()
    {
        Store.ResetNonSensitive(null);
        EngineSettingsChanged();
        ApplyTheme();
        ApplyPetSettings();
        ApplyHotkeys();
        ApplyMute();
        Focus.Refresh();
    }

    // ------------------------------------------------------------------ shortcuts

    public void ApplyHotkeys()
    {
        var h = Store.Current.Engine.Hotkeys;
        var talk = _hotkeys.Register("Talk", h.Jarvis, () => Dispatch(StartTalk), "Ctrl+Shift+Alt+Q");
        var ask = _hotkeys.Register("Ask", h.Ask, () =>
        {
            var foreground = Native.GetForegroundWindow(); // capture the source before anything else moves
            Dispatch(() => StartAsk(foreground));
        }, "Ctrl+Shift+Alt+L");
        TalkHotkey = new HotkeyState(talk.Requested, talk.Active, talk.Error);
        AskHotkey = new HotkeyState(ask.Requested, ask.Active, ask.Error);
        RaiseStatus();
    }

    public void SuspendHotkeys()
    {
        _hotkeys.Unregister("Talk");
        _hotkeys.Unregister("Ask");
    }

    public void ResumeHotkeys() => ApplyHotkeys();

    // ------------------------------------------------------------------ startup registration

    public void SyncStartup()
    {
        try
        {
            var exe = Environment.ProcessPath ?? "";
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Luma");
            // Development builds never replace the installed startup entry.
            if (!exe.StartsWith(installed, StringComparison.OrdinalIgnoreCase)) return;
            using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (Store.Current.Pet.LaunchAtLogin) run.SetValue(LumaPaths.RunValueName, $"\"{exe}\" --startup", RegistryValueKind.String);
            else run.DeleteValue(LumaPaths.RunValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) { Log.Warn("Startup registration failed: " + ex.GetType().Name); }
    }

    // ------------------------------------------------------------------ engine notices & announcements

    private void OnEngineNotice(string title, string message, string level)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (_surfaceOwner == "voice" && _bubble?.IsOpen == true)
        {
            if (level != "info") _bubble.SetStatus(message, level == "error" ? "error" : "info");
            return;
        }
        if (level is "error" or "warning") Notice(title, message, level == "error" ? "error" : "info", 6000);
    }

    private async Task AnnounceAsync(JarvisLifecycleAnnouncement announcement)
    {
        if (announcement == null) return;
        var delivered = false;
        try { delivered = await _live.TryAnnounceLifecycleAsync(announcement); }
        catch (Exception ex) { Log.Warn("Announcement failed: " + ex.GetType().Name); }
        if (delivered) return;
        if (!string.IsNullOrWhiteSpace(announcement.FallbackSpeech) && Store.Current.Voice.SpeakReplies)
            TtsService.Instance.Speak(announcement.FallbackSpeech, "en");
        Notice(announcement.Source ?? "Luma", announcement.Detail ?? announcement.FallbackSpeech ?? "", "info", 8000);
    }

    // ------------------------------------------------------------------ browser helper

    private object OnHelperMessage(string type, JsonElement root)
    {
        switch (type)
        {
            case "luma_tabs":
            {
                if (!Store.Current.Privacy.BrowserReporting) return new { accepted = false };
                var hosts = root.TryGetProperty("hosts", out var h) && h.ValueKind == JsonValueKind.Array
                    ? h.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).Take(500).ToList()
                    : new List<string>();
                var active = root.TryGetProperty("activeHost", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : "";
                var session = root.TryGetProperty("helper", out var hp) && hp.ValueKind == JsonValueKind.Object &&
                              hp.TryGetProperty("sessionId", out var sid) && sid.ValueKind == JsonValueKind.String ? sid.GetString() : "";
                _monitor.ReportTabs(session, hosts, active);
                return new { accepted = true };
            }
            case "luma_ask":
            {
                var text = root.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                byte[] image = null;
                if (root.TryGetProperty("imageBase64", out var img) && img.ValueKind == JsonValueKind.String && img.GetString().Length < 11_000_000)
                {
                    try { image = Convert.FromBase64String(img.GetString()); } catch { image = null; }
                }
                var title = root.TryGetProperty("pageTitle", out var pt) && pt.ValueKind == JsonValueKind.String ? pt.GetString() : "";
                if (string.IsNullOrWhiteSpace(text) && image == null) return new { accepted = false };
                if (text?.Length > SelectionCapture.MaxChars) text = text[..SelectionCapture.MaxChars];
                Dispatch(() =>
                {
                    var foreground = Native.GetForegroundWindow();
                    var app = SelectionCapture.Describe(foreground).App;
                    Pet?.Attend();
                    BeginAskSurface();
                    _ = Ask.RunAsync(foreground, new AskContent(text, image, foreground, string.IsNullOrWhiteSpace(app) ? "Browser" : app, title, "browser-menu"));
                });
                return new { accepted = true };
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ settings changes

    private void OnSettingsChanged(string area)
    {
        if (area is "pet" or "reset") _ui.BeginInvoke(ApplyPetSettings);
        if (area is "focus") _ui.BeginInvoke(() => Focus?.Refresh());
        _ui.BeginInvoke(RaiseStatus);
    }

    private void RaiseStatus()
    {
        if (_studyItem != null && Focus?.Snapshot is { } f)
        {
            _studyItem.Text = !f.Studying ? "Start Study" : f.StudyPaused ? "Resume Study" : "Pause Study";
            _studyEndItem.Visible = f.Studying;
        }
        UpdatePetMenu();
        StatusChanged?.Invoke();
    }

    // ------------------------------------------------------------------ shutdown

    public void Quit(bool confirm)
    {
        if (confirm && KiroJobsRunning)
        {
            var answer = System.Windows.MessageBox.Show("A Kiro job is still running. Quitting Luma stops it (its files so far stay in the workspace folder). Quit anyway?",
                "Luma", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }
        Dispose();
        System.Windows.Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        _lifetime.Cancel();
        try { Focus?.Dispose(); } catch { }
        try { StopKiro(); } catch { }
        try { _live?.Dispose(); } catch { }
        try { _hotkeys.Dispose(); } catch { }
        try { _micMeter.Dispose(); } catch { }
        try { _browserAutomation?.Dispose(); } catch { }
        try { _timers?.Dispose(); } catch { }
        try { _automation?.Dispose(); } catch { }
        try { _bridge?.Dispose(); } catch { }
        if (_panel != null) _panel.AllowClose = true;
        foreach (var w in new Window[] { Pet, _effects, _bubble, _panel, _home, _taskPanel })
            try { w?.Close(); } catch { }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Store.Dispose();
        Log.Info("Luma stopped");
    }
}
