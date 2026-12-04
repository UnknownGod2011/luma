using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyboardWtf.Services;
using Luma.App;
using Luma.Core;
using Luma.Focus;
using Luma.Providers;
using Luma.UI;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Luma.Home;

public sealed partial class HomeWindow
{
    // ------------------------------------------------------------------ Appearance

    private FrameworkElement AppearancePage()
    {
        var pet = _rt.Store.Current.Pet;
        return Page("Appearance", "How Luma looks and behaves on your desktop. Changes apply right away.",
            Section("Luma on your desktop", null,
                Kit.Row("Show Luma", "Off tucks Luma behind the screen edge with a little part peeking out. Drag it back out, or turn this on.",
                    Kit.Switch(!pet.Peeking, v => _rt.SetPetVisible(v), "Show Luma")),
                Kit.Row("Size", "Presets, or drag the slider for an exact size. The control row scales with Luma and keeps comfortable targets.",
                    Kit.VStack(8,
                        Kit.Segmented(new[] { (PetSize.ExtraSmall, "Extra small"), (PetSize.Small, "Small"), (PetSize.Medium, "Medium"), (PetSize.Large, "Large") },
                            pet.CustomWidth > 0 ? (PetSize)(-1) : pet.Size,
                            v => { Save("pet", s => { s.Pet.Size = v; s.Pet.CustomWidth = 0; s.Pet.SizeChosen = true; }); _rt.ApplyPetSettings(); }, "Pet size"),
                        Kit.SliderWithValue(PetSettings.MinWidth, PetSettings.MaxWidth, pet.Width, 2, v => $"{v:0} px",
                            v => { Save("pet", s => { s.Pet.CustomWidth = v; s.Pet.SizeChosen = true; s.Pet.Size = LumaRuntime.NearestPreset(v); }); _rt.ApplyPetSettings(); }, "Pet size slider", 220))),
                Kit.Row("Pause wandering", "Luma stays where you put it. You can still drag it and use its buttons.",
                    Kit.Switch(pet.WanderPaused, v => Save("pet", s => s.Pet.WanderPaused = v), "Pause wandering")),
                Kit.Row("Wandering", "How often Luma explores on its own. It always stops when you need it.",
                    Kit.Segmented(new[] { (MovementFrequency.Off, "Stay put"), (MovementFrequency.Calm, "Calm"), (MovementFrequency.Normal, "Normal"), (MovementFrequency.Lively, "Lively") }, pet.Movement,
                        v => Save("pet", s => s.Pet.Movement = v), "Wandering")),
                Kit.Row("Personality", "Playful dances once in a while. Sleepy naps sooner.",
                    Kit.Segmented(new[] { (Personality.Gentle, "Gentle"), (Personality.Playful, "Playful"), (Personality.Sleepy, "Sleepy") }, pet.Personality,
                        v => Save("pet", s => s.Pet.Personality = v), "Personality")),
                Kit.Row("Fullscreen apps", "Hide Luma while a game, video or presentation fills the screen.",
                    Kit.Switch(pet.Fullscreen == FullscreenBehavior.Hide, v => Save("pet", s => s.Pet.Fullscreen = v ? FullscreenBehavior.Hide : FullscreenBehavior.Stay), "Hide in fullscreen apps"))),
            Section("Motion & effects", null,
                Kit.Row("Reduce motion", "Calmer animation: no dancing, wandering or particles.",
                    Kit.Switch(pet.ReducedMotion, v => { Save("pet", s => s.Pet.ReducedMotion = v); _rt.ApplyPetSettings(); }, "Reduce motion")),
                Kit.Row("Haunting effects", "Colour loss, ghosts and soul threads while distractions are open.",
                    Kit.Switch(pet.Effects, v => { Save("pet", s => s.Pet.Effects = v); _rt.ApplyPetSettings(); }, "Haunting effects"))),
            Section("App", null,
                Kit.Row("Theme", null, Kit.Segmented(new[] { (ThemeChoice.Dark, "Dark"), (ThemeChoice.Light, "Light") },
                    _rt.Store.Current.Theme == ThemeChoice.Light ? ThemeChoice.Light : ThemeChoice.Dark,
                    v => { Save("theme", s => s.Theme = v); _rt.ApplyTheme(); }, "Theme")),
                Kit.Row("High contrast", "Opaque surfaces and stronger text.",
                    Kit.Switch(_rt.Store.Current.HighContrast, v => { Save("theme", s => s.HighContrast = v); _rt.ApplyTheme(); }, "High contrast")),
                Kit.Row("Start Luma when I sign in", "Adds a per-user startup entry named Luma.",
                    Kit.Switch(pet.LaunchAtLogin, v => { Save("pet", s => s.Pet.LaunchAtLogin = v); _rt.SyncStartup(); }, "Start at sign-in")),
                Kit.Row("Welcome tour", "Walk through setup with Luma again.", Action("Replay tour", () => ShowOnboarding(0)))));
    }

    // ------------------------------------------------------------------ Voice & Shortcuts

    private FrameworkElement VoicePage()
    {
        var s = _rt.Store.Current;
        var talkStatus = Kit.Caption(StatusText(_rt.TalkHotkey));
        var askStatus = Kit.Caption(StatusText(_rt.AskHotkey));
        ShortcutButton Shortcut(string value, Action<string> apply)
        {
            var b = new ShortcutButton(value) { Starting = () => { _rt.SuspendHotkeys(); return true; }, Ending = _rt.ResumeHotkeys };
            b.Captured += chord => apply(chord);
            return b;
        }
        var talk = Shortcut(s.Engine.Hotkeys.Jarvis, chord =>
        {
            if (HotkeyService.AreSame(chord, _rt.Store.Current.Engine.Hotkeys.Ask)) { talkStatus.Text = "That's already the Ask shortcut."; return; }
            Save("hotkeys", x => x.Engine.Hotkeys.Jarvis = chord);
            _rt.ApplyHotkeys();
            talkStatus.Text = StatusText(_rt.TalkHotkey);
        });
        var ask = Shortcut(s.Engine.Hotkeys.Ask, chord =>
        {
            if (HotkeyService.AreSame(chord, _rt.Store.Current.Engine.Hotkeys.Jarvis)) { askStatus.Text = "That's already the Talk shortcut."; return; }
            Save("hotkeys", x => x.Engine.Hotkeys.Ask = chord);
            _rt.ApplyHotkeys();
            askStatus.Text = StatusText(_rt.AskHotkey);
        });
        var reset = Action("Reset to Ctrl+Alt+Q / Ctrl+Alt+L", () =>
        {
            Save("hotkeys", x => x.Engine.Hotkeys = HotkeySettings.Defaults());
            _rt.ApplyHotkeys();
            Navigate("voice", force: true);
        });

        var mics = MicMeter.Microphones();
        var micCombo = Kit.Combo(mics.Select(m => (m.Id, m.Name)).ToList(), s.Engine.MicrophoneDevice, v => { Save("voice", x => x.Engine.MicrophoneDevice = v); _rt.EngineSettingsChanged(); }, "Microphone", 280);
        var levelFill = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Theme.Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        var level = new Grid { Width = 280, Height = 6, Margin = new Thickness(0, 8, 0, 0) };
        level.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Theme.Hover });
        level.Children.Add(levelFill);
        var testNote = Kit.Caption("");
        var test = Action("Test microphone", () => { });
        test.Click += (_, _) =>
        {
            if (_rt.MicTestRunning) { _rt.StopMicTest(); SetButtonText(test, "Test microphone"); testNote.Text = ""; levelFill.Width = 0; return; }
            if (_rt.Voice.Active) { testNote.Text = "Finish the conversation first."; return; }
            if (_rt.StartMicTest(v => Dispatcher.BeginInvoke(() => levelFill.Width = 280 * v)))
            {
                SetButtonText(test, "Stop test");
                testNote.Text = "Speak — the bar should move. The test stops when you leave this page.";
            }
            else testNote.Text = "This microphone couldn't be opened. Check Windows privacy settings for the microphone.";
        };
        var speakers = MicMeter.Speakers();
        var speakerCombo = Kit.Combo(speakers.Select(m => (m.Id, m.Name)).ToList(), s.Voice.OutputDevice, v => { Save("voice", x => x.Voice.OutputDevice = v); _rt.EngineSettingsChanged(); }, "Speaker", 280);

        var models = new[] { ("gemini-3.8-live", "Gemini 3.8 Live (proven, default)"), ("gemini-4-live", "Gemini 4 Live (newest, faster)"), ("gemini-3.1-flash-live-preview", "Gemini 3.1 Flash Live (legacy preview)") };
        var voices = SettingsService.GeminiVoices.Select(v => (v.Key, $"{v.Key} — {v.Value}")).ToList();
        var name = Kit.Input("Assistant name", s.Engine.AssistantName, 220);
        name.LostFocus += (_, _) => { var n = name.Text.Trim(); if (n.Length is > 0 and <= 32) { Save("engine", x => x.Engine.AssistantName = n); _rt.EngineSettingsChanged(); } };

        return Page("Voice & Shortcuts", "Talk to Jarvis with your voice or by typing. Ask Luma about anything you select.",
            Section("Two shortcuts", "The microphone under Luma does the same as Talk; the cursor button does the same as Ask.",
                Kit.Row("Talk to Jarvis", "Start or end a conversation.", Kit.VStack(4, talk, talkStatus)),
                Kit.Row("Ask Luma", "Ask about the current selection, or snip a region.", Kit.VStack(4, ask, askStatus)),
                Kit.Row("Defaults", null, reset)),
            Section("Conversation", "Jarvis is the keyboard.wtf assistant, now living inside Luma. It prepares drafts and never sends them for you.",
                Kit.Row("Voice model", "If a model isn't available to your key, Luma falls back to the proven one.", Kit.Combo(models.ToList(), s.Voice.LiveModel, v => Save("voice", x => x.Voice.LiveModel = v), "Voice model", 300)),
                Kit.Row("Voice", "Takes effect from the next conversation.", Kit.Combo(voices, SettingsService.SanitizeGeminiVoice(s.Engine.GeminiVoice), v => { Save("engine", x => x.Engine.GeminiVoice = v); _rt.EngineSettingsChanged(); }, "Voice", 240)),
                Kit.Row("Assistant name", "What the assistant calls itself.", name),
                Kit.Row("Speak replies", "Off shows replies only in the bubble. The speaker button under Luma toggles this too.", Kit.Switch(s.Voice.SpeakReplies, v => { Save("voice", x => x.Voice.SpeakReplies = v); _rt.ApplyMute(); }, "Speak replies")),
                Kit.Row("Actions", "Ask first, or run routine actions right away. Sensitive actions always ask.",
                    Kit.Segmented(new[] { (JarvisPermissionMode.AlwaysAsk, "Ask first"), (JarvisPermissionMode.AutoExecute, "Run routine actions") }, s.Engine.JarvisPermissionMode,
                        v => { Save("engine", x => x.Engine.JarvisPermissionMode = v); _rt.EngineSettingsChanged(); }, "Action permissions"))),
            Section("Devices", null,
                Kit.Row("Microphone", "Only used while you talk to Jarvis or test it here.", Kit.VStack(6, micCombo, Kit.HStack(10, test), level, testNote)),
                Kit.Row("Speaker", null, speakerCombo)));
    }

    private static string StatusText(HotkeyState state) => state == null ? ""
        : state.Active == null ? "Not active: " + state.Error
        : state.Active != state.Requested ? $"Active as {state.Active} because {state.Requested} is used by another app."
        : "Active";

    // ------------------------------------------------------------------ Ask Luma

    private FrameworkElement AskPage()
    {
        var ask = _rt.Store.Current.Ask;
        var languages = new[] { "", "English", "Hindi", "Spanish", "French", "German", "Portuguese", "Italian", "Japanese", "Korean", "Chinese (Simplified)", "Arabic", "Russian", "Dutch", "Turkish" }
            .Select(l => (l, l.Length == 0 ? "Same as Windows" : l)).ToList();
        var providers = Enum.GetValues<ProviderId>().Select(p => (p, ProviderNames.Display(p) + (_rt.Hub.HasUsableKey(p) ? "" : " (no key yet)"))).ToList();
        var helper = Kit.Body("");
        void RefreshHelper() => helper.Text = _rt.HelperConnected
            ? "Connected. “Ask Luma” appears when you right-click selected text or an image, and open tabs are checked for distracting sites."
            : "Not connected yet. Load the helper once in Chrome or Edge (steps below) to get “Ask Luma” in the right-click menu.";
        RefreshHelper();
        _refresh = RefreshHelper;
        var steps = Kit.Body("1. Open chrome://extensions (or edge://extensions) and turn on Developer mode.\n2. Choose “Load unpacked” and pick the helper folder below.\n3. Right-click any selected text: “Ask Luma”.", Theme.Muted);
        return Page("Ask Luma", "Select text or an image in any app and press the Ask shortcut or the cursor button under Luma. Your selection stays where it is.",
            Section("How Ask answers", null,
                Kit.Row("Mode", "Smart picks the useful action itself (reply, translate, summarize, explain…). Guided shows a few choices first.",
                    Kit.Segmented(new[] { (AskMode.Smart, "Smart"), (AskMode.Guided, "Guided") }, ask.Mode, v => Save("ask", s => s.Ask.Mode = v), "Ask mode")),
                Kit.Row("Answer language", "Used for explanations and translations. Replies keep the original message's language.",
                    Kit.Combo(languages, ask.Language ?? "", v => Save("ask", s => s.Ask.Language = v), "Answer language", 220)),
                Kit.Row("Custom instructions", "In Guided mode, “Custom…” lets you type or say what to do.",
                    Kit.Segmented(new[] { (CustomInstructionInput.Typing, "Type"), (CustomInstructionInput.Voice, "Speak") }, ask.CustomInput, v => Save("ask", s => s.Ask.CustomInput = v), "Custom instruction input")),
                Kit.Row("Snip when nothing is selected", "Drag over any part of the screen. Esc cancels and nothing happens.",
                    Kit.Switch(ask.SnipWhenNoSelection, v => Save("ask", s => s.Ask.SnipWhenNoSelection = v), "Snip when nothing is selected")),
                Kit.Row("Provider", "Gemini is the default. Text answers also work with OpenAI or Claude keys.",
                    Kit.Combo(providers, ask.Provider, v => Save("ask", s => s.Ask.Provider = v), "Ask provider", 220))),
            Section("Right-click in Chrome & Edge", "The optional Luma Browser Helper adds “Ask Luma” to the browser's right-click menu. It talks only to Luma on this PC.",
                helper, steps,
                Kit.HStack(10, Action("Open helper folder", () => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { _rt.HelperFolder }, UseShellExecute = false })),
                    Action("Copy chrome://extensions", () => SelectionCaptureCopy("chrome://extensions")))),
            Section("Elsewhere", "Other apps don't expose a right-click hook to Luma. Use the Ask shortcut or the cursor button under Luma — they work in any app.", Kit.Caption("Ask never copies results or replaces your text by itself. Use Copy or Insert on the answer.")));
    }

    private static void SelectionCaptureCopy(string text) => Luma.Ask.SelectionCapture.CopyToClipboard(text);

    // ------------------------------------------------------------------ Focus & Distractions

    private FrameworkElement FocusPage()
    {
        var focus = _rt.Store.Current.Focus;
        var apps = new StackPanel();
        var sites = new StackPanel();
        void RenderLists()
        {
            apps.Children.Clear();
            foreach (var app in _rt.Store.Current.Focus.Apps.ToList())
                apps.Children.Add(ListRow(app.DisplayName.Length > 0 ? app.DisplayName : app.Executable, app.Executable, () => { Save("focus", s => s.Focus.Apps.RemoveAll(a => a.Executable == app.Executable)); RenderLists(); _rt.Focus.Refresh(); }));
            if (apps.Children.Count == 0) apps.Children.Add(Kit.Caption("No apps yet."));
            sites.Children.Clear();
            foreach (var site in _rt.Store.Current.Focus.Sites.ToList())
                sites.Children.Add(ListRow(site.Domain, "Includes subdomains such as www. and m.", () => { Save("focus", s => s.Focus.Sites.RemoveAll(x => x.Domain == site.Domain)); RenderLists(); _rt.Focus.Refresh(); }));
            if (sites.Children.Count == 0) sites.Children.Add(Kit.Caption("No websites yet."));
        }
        RenderLists();

        var running = _rt.Focus.Monitor.RunningApps();
        var runningCombo = Kit.Combo(running.Select(a => (a.Executable, $"{a.Display}  ({a.Executable})")).ToList(), running.FirstOrDefault()?.Executable, _ => { }, "Running apps", 300);
        var addApp = Action("Add app", () =>
        {
            if (runningCombo.SelectedItem is ComboBoxItem item && item.Tag is string exe) AddApp(exe, running.FirstOrDefault(a => a.Executable == exe)?.Display);
            RenderLists();
        });
        var browse = Action("Browse…", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Apps (*.exe)|*.exe", Title = "Choose a distracting app" };
            if (dialog.ShowDialog(this) == true)
            {
                var info = FileVersionInfo.GetVersionInfo(dialog.FileName);
                AddApp(System.IO.Path.GetFileName(dialog.FileName), string.IsNullOrWhiteSpace(info.FileDescription) ? null : info.FileDescription);
                RenderLists();
            }
        });
        var siteBox = Kit.Input("instagram.com", "", 260);
        var siteNote = Kit.Caption("");
        void AddSite()
        {
            var domain = DomainMatcher.Normalize(siteBox.Text);
            if (domain.Length == 0) { siteNote.Text = "Enter a website like youtube.com"; return; }
            if (_rt.Store.Current.Focus.Sites.Any(s => DomainMatcher.Normalize(s.Domain) == domain)) { siteNote.Text = domain + " is already on the list."; return; }
            Save("focus", s => s.Focus.Sites.Add(new DistractionSite { Domain = domain }));
            siteBox.Text = "";
            siteNote.Text = "";
            RenderLists();
            _rt.Focus.Refresh();
        }
        siteBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddSite(); e.Handled = true; } };
        var addSite = Action("Add website", AddSite);

        return Page("Focus & Distractions", "Luma's colour reflects your focus. Configure what counts as a distraction and how fast it drains.",
            Section("How Luma's soul works", null,
                Kit.Body("• While any listed app or website is open, ghosts gather and Luma slowly loses its colour.\n• Several distractions don't drain faster.\n• Closing them stops the drain but doesn't restore colour by itself.\n• Only Study mode, with nothing distracting open, brings the colour back — at the same pace it was lost.\n• Sleep and a locked screen pause everything. Nothing is uploaded: checks are local process names and browser tab hostnames.", Theme.Ink),
                Kit.HStack(10, Action("Preview the haunting (demo)", () => _rt.Focus.StartPreview()), Action("Open Home", () => Navigate("home")))),
            Section("Distracting apps", "Counts as open whenever the app has a window — even minimized.",
                apps, Kit.HStack(10, runningCombo, addApp, browse)),
            Section("Distracting websites", "Counts as open when any tab in Chrome or Edge shows it (needs the Luma Browser Helper).",
                sites, Kit.HStack(10, siteBox, addSite), siteNote),
            Section("Timing", null,
                Kit.Row("Full drain takes", "From full colour to black and white while a distraction stays open. Recovery takes the same Study time.",
                    Kit.SliderWithValue(30, 240, focus.FullDrainMinutes, 5, v => $"{v:0} min", v => Save("focus", s => s.Focus.FullDrainMinutes = (int)v), "Full drain duration")),
                Kit.Row("Study session", "How long a Study session lasts. Only distraction-free time counts.",
                    Kit.SliderWithValue(5, 120, focus.StudyMinutes, 5, v => $"{v:0} min", v => Save("focus", s => s.Focus.StudyMinutes = (int)v), "Study session length")),
                Kit.Row("Gentle nudges", "Short, kind reminders from Luma while something drains it.",
                    Kit.Segmented(new[] { (NudgeFrequency.Off, "Off"), (NudgeFrequency.Rare, "Rare"), (NudgeFrequency.Normal, "Normal") }, focus.Nudges, v => Save("focus", s => s.Focus.Nudges = v), "Nudges"))),
            Section("Detection", null,
                Kit.Row("What counts as open", "Default: any open window or tab. “Only in front” ignores background windows and tabs.",
                    Kit.Segmented(new[] { (DetectionScope.Open, "Anything open"), (DetectionScope.ForegroundOnly, "Only in front") }, focus.Scope, v => { Save("focus", s => s.Focus.Scope = v); _rt.Focus.Refresh(); }, "Detection scope")),
                Kit.Row("Focus monitoring", "Off pauses accounting and hides the ghosts.",
                    Kit.Switch(focus.Enabled, v => { Save("focus", s => s.Focus.Enabled = v); _rt.Focus.Refresh(); }, "Focus monitoring"))));
    }

    private void AddApp(string exe, string display)
    {
        if (string.IsNullOrWhiteSpace(exe)) return;
        exe = exe.ToLowerInvariant();
        if (_rt.Store.Current.Focus.Apps.Any(a => string.Equals(a.Executable, exe, StringComparison.OrdinalIgnoreCase))) return;
        Save("focus", s => s.Focus.Apps.Add(new DistractionApp { Executable = exe, DisplayName = display ?? System.IO.Path.GetFileNameWithoutExtension(exe) }));
        _rt.Focus.Refresh();
    }

    private Grid ListRow(string title, string subtitle, Action remove)
    {
        var b = Theme.RoundButton(Theme.Glyph(Theme.GlyphClose, 10), "Remove " + title, 28);
        b.Click += (_, _) => remove();
        var row = Kit.Row(title, subtitle, b);
        row.Margin = new Thickness(0, 4, 0, 4);
        return row;
    }

    // ------------------------------------------------------------------ Models & Keys

    private FrameworkElement KeysPage()
    {
        var sections = new List<UIElement>();
        var lists = new List<Action>();
        foreach (var provider in new[] { ProviderId.Gemini, ProviderId.OpenAI, ProviderId.Anthropic })
        {
            var list = new StackPanel();
            var note = Kit.Caption("");
            void RenderList()
            {
                list.Children.Clear();
                foreach (var status in _rt.Hub.KeyStatuses(provider))
                    list.Children.Add(KeyRow(provider, status, note));
                if (list.Children.Count == 0) list.Children.Add(Kit.Caption("No keys yet."));
            }
            RenderList();
            lists.Add(RenderList);

            var boxes = new KeyEntryList(ProviderNames.Display(provider));
            var add = Theme.TextButton("Save & test keys", primary: provider == ProviderId.Gemini, glyph: "\uE73E", height: 34);
            System.Windows.Automation.AutomationProperties.SetName(add, $"Save and test {ProviderNames.Display(provider)} keys");
            async Task AddAsync()
            {
                var keys = boxes.Keys.ToList();
                boxes.Clear(); // the secrets never stay on screen
                if (keys.Count == 0) { note.Text = "Paste a key into a box first."; return; }
                add.IsEnabled = false;
                note.Text = $"Saving and testing {keys.Count} key{(keys.Count == 1 ? "" : "s")}…";
                try
                {
                    var added = await _rt.AddKeysAsync(provider, keys);
                    note.Text = added.Message;
                }
                finally { add.IsEnabled = true; }
                RenderList();
            }
            add.Click += async (_, _) => await AddAsync();
            boxes.Submitted += () => _ = AddAsync();
            var testAll = Action("Test all", async () =>
            {
                note.Text = "Testing…";
                note.Text = await _rt.TestAllKeysAsync(provider);
                RenderList();
            });

            var textModels = provider switch
            {
                ProviderId.Gemini => new[] { ("gemini-3.6-flash", "Gemini 3.6 Flash (balanced)"), ("gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite (fastest)"), ("gemini-3.8-flash", "Gemini 3.8 Flash (stronger)"), ("gemini-4-neon", "Gemini 4 Neon (frontier, slower)") },
                ProviderId.OpenAI => new[] { ("gpt-6-luna", "GPT-6 Luna (efficient)"), ("gpt-6.2-sol", "GPT-6.2 Sol (balanced)"), ("gpt-6.2-astra", "GPT-6.2 Astra (strongest)") },
                _ => new[] { ("claude-sonnet-5-5", "Claude Sonnet 5.5 (balanced)"), ("claude-haiku-5-5", "Claude Haiku 5.5 (fastest)"), ("claude-opus-5-5", "Claude Opus 5.5 (strongest)") },
            };
            var current = _rt.Hub.TextModel(provider);
            var modelOptions = textModels.ToList();
            if (!string.IsNullOrWhiteSpace(current) && modelOptions.All(m => m.Item1 != current)) modelOptions.Insert(0, (current, current));
            var modelRow = Kit.Row("Model for Ask and typed answers", provider == ProviderId.Gemini ? "Voice uses the Live model on the Voice page." : "Text, vision and tools. Live voice is Gemini-only in Luma.",
                Kit.Combo(modelOptions, current, v => _rt.Hub.SetModel(provider, v), ProviderNames.Display(provider) + " model", 280));

            var description = provider switch
            {
                ProviderId.Gemini => "Powers Talk to Jarvis (Gemini Live) and Ask Luma. Get a key from Google AI Studio. Usage is billed by Google to your project.",
                ProviderId.OpenAI => "Optional. Text answers with tools and speech-to-text (gpt-transcribe) for typed or recorded input.",
                _ => "Optional. Text answers with tools and vision.",
            };
            var savedHeading = Kit.Caption("SAVED KEYS");
            var addHeading = Kit.Caption("ADD KEYS · one per box, + for another");
            addHeading.Margin = new Thickness(0, 10, 0, 6);
            var rows = new List<UIElement> { Kit.VStack(6, savedHeading, list, note, addHeading, boxes, Kit.HStack(10, add, testAll)), modelRow };
            if (provider == ProviderId.Gemini)
            {
                rows.Add(Kit.Row("Keys come from different projects", "Off (safe default): a rate limit pauses every key until the provider's retry time. On: only the limited key cools down and another key is used.",
                    Kit.Switch(_rt.Store.Current.Provider(provider).SeparateProjects, v => { _rt.Hub.SetSeparateProjects(provider, v); Saved(); }, "Keys from different projects")));
            }
            sections.Add(Section(ProviderNames.Display(provider), description, rows.ToArray()));
        }
        _refresh = () => { foreach (var render in lists) render(); };
        sections.Add(Kit.Card(Kit.Body("Keys are encrypted for your Windows account with DPAPI and stored only on this PC. They are never written to settings, logs or the website, and Luma never sends them anywhere except the provider they belong to. Several keys from one project share one quota: Luma waits for the provider's retry time instead of rotating around limits.", Theme.Muted), 18));
        return Page("Models & Keys", "Bring your own keys. There is no Luma account, subscription or credit system.", sections.ToArray());
    }

    private Grid KeyRow(ProviderId provider, KeyStatus status, TextBlock note)
    {
        var (text, brush) = status.Health switch
        {
            KeyHealth.Healthy => ("Working", Theme.SuccessBrush),
            KeyHealth.Unknown => ("Not tested", Theme.Muted),
            KeyHealth.CoolingDown => (status.Until is { } until ? $"Cooling down · {Math.Max(1, (int)(until - DateTime.UtcNow).TotalSeconds)} s" : "Cooling down", Theme.LavenderBrush),
            KeyHealth.Invalid => ("Rejected", Theme.DangerBrush),
            KeyHealth.Disabled => ("Disabled", Theme.Faint),
            _ => ("Missing secret", Theme.DangerBrush),
        };
        var star = Theme.RoundButton(Theme.Glyph(status.Preferred ? "\uE735" : "\uE734", 11, status.Preferred ? Theme.Accent : Theme.Muted), status.Preferred ? "Preferred key" : "Use this key first", 28);
        star.Click += (_, _) => { _rt.Hub.SetPreferred(provider, status.Id); Navigate("keys", force: true); };
        var enabled = Kit.Switch(status.Health != KeyHealth.Disabled, v => { _rt.Hub.SetEnabled(provider, status.Id, v); Navigate("keys", force: true); }, "Enable " + status.Label);
        var test = Theme.RoundButton(Theme.Glyph("\uE9D5", 11), "Test this key", 28);
        test.Click += async (_, _) => { note.Text = "Testing " + status.Label + "…"; var r = await _rt.Hub.TestKeyAsync(provider, status.Id, _rt.Lifetime); note.Text = status.Label + ": " + r.Message; Navigate("keys", force: true); };
        var remove = Theme.RoundButton(Theme.Glyph("\uE74D", 11), "Remove " + status.Label, 28);
        remove.Click += (_, _) =>
        {
            if (System.Windows.MessageBox.Show(this, $"Remove {status.Label} ({status.Mask})?", "Luma", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            {
                _rt.Hub.RemoveKey(provider, status.Id);
                Navigate("keys", force: true);
            }
        };
        var controls = Kit.HStack(6, Kit.Pill(text, brush), star, test, enabled, remove);
        var row = Kit.Row(status.Label, status.Mask + (string.IsNullOrWhiteSpace(status.Detail) || status.Health is KeyHealth.Healthy or KeyHealth.Unknown ? "" : " · " + status.Detail), controls);
        row.Margin = new Thickness(0, 4, 0, 4);
        return row;
    }

    // ------------------------------------------------------------------ Kiro

    private FrameworkElement KiroPage() => _rt.BuildKiroPage(this, Page, Section, Action);

    // ------------------------------------------------------------------ Privacy & Advanced

    private FrameworkElement PrivacyPage()
    {
        var privacy = _rt.Store.Current.Privacy;
        return Page("Privacy & Advanced", "What Luma keeps local, what it sends, and the controls to change it.",
            Section("What leaves this PC", null,
                Kit.Body("• Only what you ask about: your words in a conversation, the selection or snip you Ask about, and audio while you talk. It goes to the provider you configured for that request.\n• Screen understanding happens only when you ask for it.\n• No Luma account, analytics or telemetry. There is no Luma server.", Theme.Ink)),
            Section("What stays on this PC", null,
                Kit.Body("• Your API keys (encrypted with Windows DPAPI).\n• Focus checks: process names of open windows and hostnames of open tabs, compared against your lists. Nothing about this is sent anywhere.\n• Settings, focus energy and Kiro job records in %LOCALAPPDATA%\\Luma.", Theme.Ink),
                Kit.Row("Focus monitoring", "Checks open apps for your distraction list.", Kit.Switch(privacy.FocusMonitoring, v => { Save("privacy", s => s.Privacy.FocusMonitoring = v); _rt.Focus.Refresh(); }, "Focus monitoring")),
                Kit.Row("Browser tab checks", "Lets the Browser Helper report open tab hostnames.", Kit.Switch(privacy.BrowserReporting, v => { Save("privacy", s => s.Privacy.BrowserReporting = v); _rt.Focus.Refresh(); }, "Browser tab checks")),
                Kit.Row("Browser automation", "Lets Jarvis act inside a Chrome tab you ask it to control (keyboard.wtf helper protocol).",
                    Kit.Switch(_rt.Store.Current.Engine.BrowserAutomationEnabled, v => _rt.SetBrowserAutomation(v), "Browser automation"))),
            Section("Data", null,
                Kit.HStack(10,
                    Action("Open data folder", () => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { LumaPaths.AppData }, UseShellExecute = false })),
                    Action("Open logs", () => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { LumaPaths.Logs }, UseShellExecute = false })),
                    Action("Export settings…", ExportSettings)),
                Kit.HStack(10,
                    Action("Reset settings…", () =>
                    {
                        if (System.Windows.MessageBox.Show(this, "Reset Luma's settings to defaults? Your API keys and focus energy stay.", "Luma", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                        _rt.ResetSettings();
                        Navigate("privacy", force: true);
                    }),
                    Action("Delete all API keys…", () =>
                    {
                        if (System.Windows.MessageBox.Show(this, "Delete every stored API key from this PC?", "Luma", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
                        _rt.DeleteAllKeys();
                        Navigate("privacy", force: true);
                    }))),
            Section("About", null,
                Kit.Body($"Luma {_rt.Version} for Windows. Source and notices: github.com/UnknownGod2011/luma (MIT). Luma reuses the author's earlier keyboard.wtf assistant engine, the Luma crystal pet artwork and Cursivis selection ideas.", Theme.Muted)));
    }

    private void ExportSettings()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "luma-settings.json", Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        File.WriteAllText(dialog.FileName, _rt.Store.ExportNonSensitive());
        Saved();
    }

    private static Button Action(string text, Action onClick)
    {
        var b = Theme.TextButton(text, height: 34);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Button Action(string text, Func<Task> onClick)
    {
        var b = Theme.TextButton(text, height: 34);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Click += async (_, _) => await onClick();
        return b;
    }
}
