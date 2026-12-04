using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Luma.Core;
using Luma.Focus;
using Luma.Pet;
using Luma.Providers;
using Luma.UI;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Luma.Home;

/// <summary>Luma guides setup itself: the real animated pet narrates each short step.</summary>
public sealed partial class HomeWindow
{
    private int _step;
    private HomeStage _guide;
    private const int StepCount = 8;

    public void ShowOnboarding(int step = 0)
    {
        _onboarding = true;
        _sidebar.Visibility = Visibility.Collapsed;
        Grid.SetColumn(_host, 0);
        Grid.SetColumnSpan(_host, 2);
        _step = Math.Clamp(step, 0, StepCount - 1);
        _rt.Store.Update("onboarding", s => s.OnboardingStep = _step);
        RenderStep();
    }

    private void EndOnboardingLayout()
    {
        _onboarding = false;
        _sidebar.Visibility = Visibility.Visible;
        Grid.SetColumn(_host, 1);
        Grid.SetColumnSpan(_host, 1);
        _guide = null;
    }

    private void RenderStep()
    {
        _refresh = null;
        _rt.StopMicTest();
        var layout = new Grid { Margin = new Thickness(26, 4, 26, 22) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var size = Math.Clamp(110 + _rt.Store.Current.Pet.Width * 0.62, 140, 240);
        _guide ??= new HomeStage(230);
        if (_guide.Parent is Panel oldParent) oldParent.Children.Remove(_guide);
        _guide.SpriteWidth = _step == 4 ? size * 1.15 : 230;
        _guide.Margin = new Thickness(0, 0, 22, 0);
        layout.Children.Add(_guide);

        var (title, say, body) = StepContent();
        _guide.Say(say);
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 470, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(Kit.Caption($"STEP {_step + 1} OF {StepCount}"));
        var heading = Kit.Title(title);
        heading.Margin = new Thickness(0, 6, 0, 10);
        panel.Children.Add(heading);
        panel.Children.Add(body);

        var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 26, 0, 14) };
        for (var i = 0; i < StepCount; i++)
            dots.Children.Add(new Border { Width = i == _step ? 22 : 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 6, 0), Background = i <= _step ? Theme.Accent : Theme.Hover });
        panel.Children.Add(dots);

        var back = Theme.TextButton("Back", height: 38);
        back.IsEnabled = _step > 0;
        back.Click += (_, _) => Go(_step - 1);
        var next = Theme.TextButton(_step == StepCount - 1 ? "Put Luma on my desktop" : "Continue", primary: true, glyph: _step == StepCount - 1 ? "\uE73E" : null, height: 38);
        next.Click += (_, _) => { if (_step == StepCount - 1) Finish(); else Go(_step + 1); };
        var skip = Theme.TextButton("Skip setup", height: 38);
        skip.Click += Finish;
        panel.Children.Add(Kit.HStack(10, back, next, skip));

        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, VerticalContentAlignment = VerticalAlignment.Center };
        Grid.SetColumn(scroll, 1);
        layout.Children.Add(scroll);
        Show(layout);

        _guide.Clicked -= GuideClicked;
        _guide.Clicked += GuideClicked;
        _guide.Dragged -= GuideDragged;
        _guide.Dragged += GuideDragged;
        _refresh = () =>
        {
            var f = _rt.Focus.Snapshot;
            if (f == null || _guide == null) return;
            _guide.SetFocus(f.DisplayEnergy, f.DisplayDraining, f.DisplayRestoring, f.StudyActive && !f.Preview, Math.Max(1, f.Causes.Count), _rt.Store.Current.Pet.ReducedMotion, _rt.Store.Current.Pet.Effects);
        };
        _refresh();
    }

    private void Finish(object sender = null, RoutedEventArgs e = null) => Finish();

    private void Finish()
    {
        _rt.CompleteOnboarding();
        EndOnboardingLayout();
        Navigate("home", force: true);
        Hide(); // setup ends with Luma on the desktop; Home reopens from the pet, tray or Start menu
    }

    private void Go(int step)
    {
        _step = Math.Clamp(step, 0, StepCount - 1);
        _rt.Store.Update("onboarding", s => s.OnboardingStep = _step);
        RenderStep();
        if (_step == 1) _guide?.Play(PetAction.Wave);
    }

    private void GuideClicked()
    {
        if (_step == 0) _guide.Say("Hee! That tickles. Try dragging me around, too.");
    }

    private void GuideDragged()
    {
        if (_step == 0) _guide.Say("Wheee! You've got it. On your desktop you can drag me anywhere.");
    }

    private (string Title, string Say, UIElement Body) StepContent()
    {
        var s = _rt.Store.Current;
        switch (_step)
        {
            case 0:
                return ("Meet Luma", "Hi, I'm Luma! I live on your desktop. Drag me, or click me to make me hop.",
                    Kit.VStack(12,
                        Kit.Body("Luma is a small crystal companion that stays on your desktop: blinking, looking around, following your cursor and wandering now and then.", Theme.Ink, 14),
                        Kit.Body("Hover over or just below Luma to reveal four buttons: talk to Jarvis, Ask Luma about a selection, mute its voice, and quick settings.", Theme.Muted, 13.5),
                        Kit.Body("There's no account and nothing to sign up for. You bring your own AI key.", Theme.Muted, 13.5)));
            case 1:
            {
                var paste = new KeyEntryList("Gemini");
                var note = Kit.Body(KeysSummary(), Theme.Muted);
                var add = Theme.TextButton("Save & test keys", primary: true, glyph: "\uE73E", height: 36);
                System.Windows.Automation.AutomationProperties.SetName(add, "Save and test Gemini keys");
                async Task AddAsync()
                {
                    var lines = paste.Keys.ToList();
                    paste.Clear();
                    if (lines.Count == 0) { note.Text = "Paste a key into the box first, or skip this step."; return; }
                    add.IsEnabled = false;
                    note.Text = "Saving and testing…";
                    _guide?.SetActivity(PetState.Thinking);
                    try
                    {
                        var result = await _rt.AddKeysAsync(ProviderId.Gemini, lines);
                        note.Text = result.Message + "\n" + KeysSummary();
                        if (result.Working > 0) { _guide?.Play(PetAction.Celebrate); _guide?.Say("Yay, I can think now! Your keys stay encrypted on this PC."); }
                        else _guide?.Say("Hmm, that key didn't work. You can try another or skip for now.");
                    }
                    finally { add.IsEnabled = true; _guide?.SetActivity(PetState.Idle); }
                }
                add.Click += async (_, _) => await AddAsync();
                paste.Submitted += () => _ = AddAsync();
                var separate = Kit.Row("These keys come from different Google projects", "Leave off if they share one project: then a rate limit pauses all keys until Google's retry time.",
                    Kit.Switch(s.Provider(ProviderId.Gemini).SeparateProjects, v => _rt.Hub.SetSeparateProjects(ProviderId.Gemini, v), "Keys from different projects"));
                return ("Add your Gemini key", "I use Gemini to talk and to understand what you select. Your key never leaves this PC except to reach Google.",
                    Kit.VStack(12,
                        Kit.Body("Create a key in Google AI Studio and paste it below. Have several? Press “Add another key” for each, or paste them all at once and Luma gives each its own box. Luma picks a healthy key and waits out rate limits on its own.", Theme.Ink, 14),
                        paste, Kit.HStack(10, add), note, separate,
                        Kit.Caption("Google bills usage to your project. Luma itself is free and has no account. Skip this step to use the pet and focus features without a key.")));
            }
            case 2:
            {
                var mics = MicMeter.Microphones();
                var combo = Kit.Combo(mics.Select(m => (m.Id, m.Name)).ToList(), s.Engine.MicrophoneDevice, v => { _rt.Store.Update("voice", x => x.Engine.MicrophoneDevice = v); _rt.EngineSettingsChanged(); }, "Microphone", 320);
                var fill = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = Theme.Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                var bar = new Grid { Width = 320, Height = 8 };
                bar.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = Theme.Hover });
                bar.Children.Add(fill);
                var note = Kit.Caption("");
                var test = Theme.TextButton("Test microphone", glyph: Theme.GlyphMic, height: 36);
                test.Click += (_, _) =>
                {
                    if (_rt.MicTestRunning) { _rt.StopMicTest(); fill.Width = 0; note.Text = ""; return; }
                    var heard = false;
                    if (_rt.StartMicTest(v => Dispatcher.BeginInvoke(() =>
                        {
                            fill.Width = 320 * v;
                            if (v > 0.55 && !heard) { heard = true; _guide?.SetActivity(PetState.Listening); _guide?.Say("I can hear you!"); }
                        })))
                        note.Text = "Speak — the bar should move. Click again to stop.";
                    else note.Text = "This microphone couldn't be opened. Check Windows privacy settings, or just type to Jarvis later.";
                };
                var speak = Kit.Row("Speak replies out loud", "You can mute any time with the speaker button under Luma.",
                    Kit.Switch(s.Voice.SpeakReplies, v => { _rt.Store.Update("voice", x => x.Voice.SpeakReplies = v); _rt.ApplyMute(); }, "Speak replies"));
                return ("Your microphone", "Say something and I'll show you how well I can hear. I only listen while you're talking to Jarvis.",
                    Kit.VStack(12, Kit.Body("Luma never listens in the background. The microphone opens only when you press Talk, and closes when the conversation ends.", Theme.Ink, 14),
                        combo, Kit.HStack(10, test), bar, note, speak));
            }
            case 3:
            {
                var talk = new ShortcutButton(s.Engine.Hotkeys.Jarvis) { Starting = () => { _rt.SuspendHotkeys(); return true; }, Ending = _rt.ResumeHotkeys };
                var ask = new ShortcutButton(s.Engine.Hotkeys.Ask) { Starting = () => { _rt.SuspendHotkeys(); return true; }, Ending = _rt.ResumeHotkeys };
                var talkState = Kit.Caption(HotkeyText(_rt.TalkHotkey));
                var askState = Kit.Caption(HotkeyText(_rt.AskHotkey));
                talk.Captured += c => { _rt.Store.Update("hotkeys", x => x.Engine.Hotkeys.Jarvis = c); _rt.ApplyHotkeys(); talkState.Text = HotkeyText(_rt.TalkHotkey); };
                ask.Captured += c => { _rt.Store.Update("hotkeys", x => x.Engine.Hotkeys.Ask = c); _rt.ApplyHotkeys(); askState.Text = HotkeyText(_rt.AskHotkey); };
                return ("Two ways to get help", "Press Talk to chat with Jarvis, or select something anywhere and press Ask.",
                    Kit.VStack(12,
                        Kit.Row("Talk to Jarvis", "Voice (or typing) with the keyboard.wtf assistant: open apps, find files, control tabs, look at your screen when asked, prepare drafts.", Kit.VStack(4, talk, talkState)),
                        Kit.Row("Ask Luma", "Select text or an image in any app, then press Ask. Nothing selected? Snip a region instead.", Kit.VStack(4, ask, askState)),
                        Kit.Caption("Click a shortcut to change it. Luma tells you if another app already uses it.")));
            }
            case 4:
            {
                var sizeRow = Kit.Segmented(new[] { (PetSize.ExtraSmall, "Extra small"), (PetSize.Small, "Small"), (PetSize.Medium, "Medium"), (PetSize.Large, "Large") },
                    s.Pet.CustomWidth > 0 ? (PetSize)(-1) : s.Pet.Size,
                    v => { _rt.Store.Update("pet", x => { x.Pet.Size = v; x.Pet.CustomWidth = 0; x.Pet.SizeChosen = true; }); _rt.ApplyPetSettings(); RenderStep(); }, "Pet size");
                return ("How big should I be?", "Pick my size on your desktop. I'll stay small and out of the way.",
                    Kit.VStack(12,
                        Kit.Row("Size on the desktop", null, sizeRow),
                        Kit.Row("Wandering", null, Kit.Segmented(new[] { (MovementFrequency.Off, "Stay put"), (MovementFrequency.Calm, "Calm"), (MovementFrequency.Normal, "Normal"), (MovementFrequency.Lively, "Lively") }, s.Pet.Movement, v => _rt.Store.Update("pet", x => x.Pet.Movement = v), "Wandering")),
                        Kit.Row("Personality", null, Kit.Segmented(new[] { (Personality.Gentle, "Gentle"), (Personality.Playful, "Playful"), (Personality.Sleepy, "Sleepy") }, s.Pet.Personality, v => _rt.Store.Update("pet", x => x.Pet.Personality = v), "Personality")),
                        Kit.Row("Reduce motion", "Calmer animation without dancing or particles.", Kit.Switch(s.Pet.ReducedMotion, v => { _rt.Store.Update("pet", x => x.Pet.ReducedMotion = v); _rt.ApplyPetSettings(); }, "Reduce motion"))));
            }
            case 5:
            {
                var list = Kit.Body("", Theme.Ink);
                void Render() => list.Text = "Apps: " + string.Join(", ", _rt.Store.Current.Focus.Apps.Select(a => a.DisplayName.Length > 0 ? a.DisplayName : a.Executable).DefaultIfEmpty("none")) +
                    "\nWebsites: " + string.Join(", ", _rt.Store.Current.Focus.Sites.Select(x => x.Domain).DefaultIfEmpty("none"));
                Render();
                var running = _rt.Focus.Monitor.RunningApps();
                var combo = Kit.Combo(running.Select(a => (a.Executable, a.Display)).ToList(), running.FirstOrDefault()?.Executable, _ => { }, "Running apps", 230);
                var addApp = Theme.TextButton("Add app", height: 34);
                addApp.Click += (_, _) => { if (combo.SelectedItem is ComboBoxItem item && item.Tag is string exe) { AddApp(exe, running.FirstOrDefault(a => a.Executable == exe)?.Display); Render(); } };
                var site = Kit.Input("youtube.com", "", 230);
                var addSite = Theme.TextButton("Add website", height: 34);
                addSite.Click += (_, _) =>
                {
                    var d = DomainMatcher.Normalize(site.Text);
                    if (d.Length == 0 || _rt.Store.Current.Focus.Sites.Any(x => DomainMatcher.Normalize(x.Domain) == d)) return;
                    _rt.Store.Update("focus", x => x.Focus.Sites.Add(new DistractionSite { Domain = d }));
                    site.Text = "";
                    Render();
                };
                var preview = Theme.TextButton("Show me what happens", primary: true, glyph: "\uE7B3", height: 36);
                preview.Click += (_, _) => { _rt.Focus.StartPreview(); _guide?.Say("This is a sped-up preview. Real draining is slow — and real focus brings me back."); };
                return ("Study mode & my soul", "When a distraction is open, ghosts drink my colour. Focus with Study mode and it slowly comes back.",
                    Kit.VStack(12,
                        Kit.Body("While a listed app has any window open (even minimized) or a listed site is open in any tab, Luma slowly turns black and white. Closing it stops the drain. Only Study mode with nothing distracting open restores the colour — at the same pace it was lost.", Theme.Ink, 14),
                        list, Kit.HStack(8, combo, addApp), Kit.HStack(8, site, addSite),
                        Kit.Row("Full drain takes", null, Kit.SliderWithValue(30, 240, s.Focus.FullDrainMinutes, 5, v => $"{v:0} min", v => _rt.Store.Update("focus", x => x.Focus.FullDrainMinutes = (int)v), "Full drain", 200)),
                        Kit.Row("Study session", null, Kit.SliderWithValue(5, 120, s.Focus.StudyMinutes, 5, v => $"{v:0} min", v => _rt.Store.Update("focus", x => x.Focus.StudyMinutes = (int)v), "Study session", 200)),
                        Kit.HStack(10, preview),
                        Kit.Caption("The preview is a labelled demo: it doesn't change your real glow. Websites need the optional Browser Helper.")));
            }
            case 6:
                return ("Kiro (optional)", "I can hand bigger coding jobs to Kiro and keep an eye on them for you.",
                    Kit.VStack(12,
                        Kit.Body("If you use the Kiro CLI, ask Jarvis to “ask Kiro to build …”. The job runs in its own workspace folder, a small panel at the top-right shows its real progress, and it keeps going after the conversation ends.", Theme.Ink, 14),
                        Kit.Body(_rt.KiroSummary, Theme.Muted),
                        Kit.Caption("Kiro needs its own login (kiro-cli login). Luma never changes your Kiro settings. You can set this up later on the Kiro page.")));
            default:
                return ("You're all set", "Find me on your desktop. Hover under me for my buttons — see you there!",
                    Kit.VStack(12,
                        Kit.Body($"Talk to Jarvis: {HotkeyText(_rt.TalkHotkey)}\nAsk Luma: {HotkeyText(_rt.AskHotkey)}\nStudy mode: the Home page or the tray icon.", Theme.Ink, 14),
                        Kit.Body("Luma lives in the tray too. Closing this window keeps Luma running.", Theme.Muted)));
        }
    }

    private string KeysSummary()
    {
        var r = _rt.Hub.Readiness(ProviderId.Gemini);
        return r.Keys == 0 ? "No Gemini key yet." : $"{r.Keys} Gemini key{(r.Keys == 1 ? "" : "s")} saved · {r.Summary}.";
    }
}
