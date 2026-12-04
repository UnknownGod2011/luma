using System.Runtime.InteropServices;
using System.Windows;
using KeyboardWtf.Models;
using Luma.Ask;
using Luma.Core;
using Luma.Pet;
using Luma.Providers;
using Luma.Talk;
using Luma.UI;

namespace Luma.App;

/// <summary>
/// Speech bubble + result panel, fed from one Transcript per exchange.
/// The bubble is temporary: it appears only while Luma responds (or for a short notice), reveals
/// the text, and fades once that response is done (after reading time for Ask answers; holding
/// while the pointer is on it). The result panel is the explicit surface for reading, copying,
/// inserting and follow-ups: it opens from the bubble's expand button or "Show last answer".
/// </summary>
public sealed partial class LumaRuntime
{
    private BubbleWindow _bubble;
    private ResultPanelWindow _panel;
    private readonly Transcript _voiceTranscript = new() { Kind = "voice", Title = "Jarvis" };
    private Transcript _askTranscript;
    private Transcript _lastTranscript;
    private Transcript.Entry _voiceUser, _voiceAnswer, _askAnswer;
    private string _surfaceOwner; // voice | ask | notice
    private bool _awaitingCustom;
    private DispatcherTimerLite _errorRecovery;

    private void CreateSurfaces()
    {
        _bubble = new BubbleWindow { ReducedMotion = Store.Current.Pet.ReducedMotion };
        _bubble.Attach(BubbleAnchor);
        _bubble.CopyRequested += CopyCurrent;
        _bubble.InsertRequested += () => _ = InsertAskAsync();
        _bubble.ExpandRequested += ExpandCurrent;
        _bubble.StopRequested += StopCurrent;
        _bubble.Submitted += OnBubbleSubmit;
        _bubble.ChipPicked += id => _ = OnChipAsync(id);
        // Dismissing only hides the bubble: a voice session, Ask request, Study or Kiro job keeps running.
        _bubble.CloseRequested += () => { if (_surfaceOwner == "ask" && _askTranscript?.Streaming != true) _awaitingCustom = false; };

        _panel = new ResultPanelWindow();
        _panel.CopyRequested += () =>
        {
            var t = _panelTranscript;
            if (t == null) return;
            var text = t.Kind == "ask" ? t.LastAssistant?.Text.ToString() : t.AllText();
            if (SelectionCapture.CopyToClipboard(Markdown.PlainText(text))) _panel.SetStatus("Copied to the clipboard.");
        };
        _panel.InsertRequested += () => _ = InsertAskAsync();
        _panel.StopRequested += StopCurrent;
        _panel.ChipPicked += id => _ = OnChipAsync(id);
        _panel.FollowUp += text =>
        {
            if (_panelTranscript?.Kind == "ask") _ = Ask.FollowUpAsync(text);
            else { _voiceTranscript.Add("user", text).Done = true; _voiceTranscript.Touch(); _ = Voice.SendTypedAsync(text); }
        };
        _errorRecovery = new DispatcherTimerLite(_ui);
    }

    private Transcript _panelTranscript;

    private void RepositionSurfaces() => _bubble?.Reposition();

    private Rect BubbleAnchor()
    {
        if (Pet != null && Pet.IsShownOnDesktop) return Pet.AnchorRectPx;
        var cursor = Native.CursorPx();
        var monitor = Native.MonitorAt((int)cursor.X, (int)cursor.Y);
        var w = monitor.Work;
        var s = monitor.Scale;
        return new Rect(w.Right - 170 * s, w.Bottom - 200 * s, 116 * s, 126 * s);
    }

    /// <summary>A short message from Luma that fades on its own and never interrupts an answer.</summary>
    public void Notice(string title, string message, string tone = "info", double hideMs = 6500)
    {
        if (_bubble == null) return;
        var answering = (_surfaceOwner == "voice" && Voice.Active && _bubble.IsOpen && _bubble.Kind == BubbleKind.Voice)
                        || (_surfaceOwner == "ask" && _bubble.IsOpen && (Ask.Busy || _askTranscript?.Streaming == true));
        if (answering)
        {
            _bubble.SetStatus(message, tone == "error" ? "error" : "info");
            return;
        }
        _surfaceOwner = "notice";
        _bubble.Notice(title, message, tone, hideMs);
    }

    private static double ReadingTimeMs(string text) => Math.Clamp(3500 + (text?.Length ?? 0) * 40.0, 5000, 30000);

    // ------------------------------------------------------------------ Talk

    /// <summary>Prepares the voice bubble without showing it: it appears only when Luma responds.</summary>
    private void BeginVoiceSurface()
    {
        _surfaceOwner = "voice";
        _voiceTranscript.Title = KeyboardWtfState.AssistantName ?? "Jarvis";
        _voiceTranscript.Subtitle = "Conversation";
        _lastTranscript = _voiceTranscript;
        _bubble.Begin(BubbleKind.Voice, _voiceTranscript.Title, "", showStop: true, present: false);
    }

    private void EnsureVoiceBubble()
    {
        if (_surfaceOwner == "voice" && _bubble.Kind == BubbleKind.Voice) return;
        BeginVoiceSurface();
    }

    private void WireVoice()
    {
        Voice.PhaseChanged += (phase, detail) =>
        {
            PetActivity = phase switch
            {
                VoicePhase.Connecting or VoicePhase.Thinking => PetState.Thinking,
                VoicePhase.Listening => PetState.Listening,
                VoicePhase.Working => PetState.Working,
                VoicePhase.Speaking => PetState.Speaking,
                VoicePhase.Error => PetState.Error,
                _ => Ask.Busy ? PetState.Thinking : PetState.Idle,
            };
            Pet?.SetActivity(PetActivity);
            Pet?.SetVoice(phase switch
            {
                VoicePhase.Connecting => VoiceIndicator.Connecting,
                VoicePhase.Listening => VoiceIndicator.Listening,
                VoicePhase.Speaking => VoiceIndicator.Speaking,
                VoicePhase.Thinking or VoicePhase.Working => VoiceIndicator.Thinking,
                _ => VoiceIndicator.Off,
            });
            if (phase == VoicePhase.Error)
                _errorRecovery.Run(2600, () => { if (!Voice.Active) { PetActivity = PetState.Idle; Pet?.SetActivity(PetState.Idle); } });
            else if (_surfaceOwner == "voice" && _bubble.IsOpen && phase != VoicePhase.Off)
                _bubble.SetStatus(detail, phase switch { VoicePhase.Listening => "listening", VoicePhase.Speaking => "listening", _ => "working" });
            RaiseStatus();
        };
        Voice.SessionStarted += () =>
        {
            EnsureVoiceBubble();
            if (!Voice.MicrophoneLive)
            {
                // Typed conversation: the input itself is the explicit surface, so it stays open.
                _bubble.Begin(BubbleKind.Voice, _voiceTranscript.Title, "Type a message", showStop: true);
                _bubble.ShowInput("Type to Jarvis…");
            }
            else
            {
                // A brief hint, then nothing until Luma actually responds.
                Notice(_voiceTranscript.Title, "Listening…", "listening", 2200);
                _surfaceOwner = "voice";
            }
        };
        Voice.UserDelta += text =>
        {
            if (_voiceUser == null || _voiceUser.Done) _voiceUser = _voiceTranscript.Add("user");
            _voiceUser.Text.Append(text);
            _voiceTranscript.Touch();
            if (_surfaceOwner == "voice" && _bubble.IsOpen && _bubble.Kind == BubbleKind.Voice) _bubble.SetUserLine(_voiceUser.Text.ToString());
        };
        Voice.AssistantStarted += () =>
        {
            if (_voiceUser != null) _voiceUser.Done = true;
            _voiceAnswer = _voiceTranscript.Add("assistant");
            EnsureVoiceBubble();
            _bubble.BeginAnswer(); // cancels any fade left over from the previous response
            if (_voiceUser != null) _bubble.SetUserLine(_voiceUser.Text.ToString());
        };
        Voice.AssistantDelta += delta =>
        {
            _voiceAnswer ??= _voiceTranscript.Add("assistant");
            _voiceAnswer.Text.Append(delta);
            _voiceTranscript.Touch();
            EnsureVoiceBubble();
            _bubble.AppendAnswer(delta);
        };
        Voice.AssistantDone += interrupted =>
        {
            if (_voiceAnswer != null)
            {
                _voiceAnswer.Done = true;
                _voiceAnswer.Interrupted = interrupted;
                _voiceTranscript.Touch();
            }
            _voiceAnswer = null;
            _voiceUser = null;
            // Fade shortly after the reply has fully appeared; the next reply cancels this.
            if (_surfaceOwner == "voice") _bubble.CompleteAnswer(showStop: Voice.Active, lingerMs: 2200);
        };
        Voice.Problem += message => Notice(_voiceTranscript.Title, message, "error", 7000);
        Voice.SessionEnded += () =>
        {
            Pet?.SetVoice(VoiceIndicator.Off);
            if (!Ask.Busy) { PetActivity = PetState.Idle; Pet?.SetActivity(PetState.Idle); }
            if (_surfaceOwner == "voice" && _bubble.IsOpen)
            {
                _bubble.HideInput();
                if (string.IsNullOrEmpty(_bubble.FullText)) _bubble.FadeAway();
                else _bubble.CompleteAnswer(showStop: false, lingerMs: 1500);
            }
            RaiseStatus();
        };
    }

    // ------------------------------------------------------------------ Ask

    /// <summary>Prepared silently: the bubble appears once there is an answer (or a choice) to show.</summary>
    private void BeginAskSurface()
    {
        _awaitingCustom = false;
        _askTranscript = new Transcript { Kind = "ask", Title = "Ask Luma" };
        _lastTranscript = _askTranscript;
        _askAnswer = null;
        _surfaceOwner = "ask";
        _bubble.Begin(BubbleKind.Ask, "Ask Luma", "", showStop: true, present: false);
        Pet?.SetAskBusy(true);
        PetActivity = PetState.Thinking;
        Pet?.SetActivity(PetActivity);
    }

    private bool PanelShowsAsk => _panel.IsVisible && _askTranscript != null && _panelTranscript == _askTranscript;
    private bool BubbleShowsAsk => _surfaceOwner == "ask" && _bubble.Kind == BubbleKind.Ask;

    private void WireAsk()
    {
        Ask.Status += (text, tone) =>
        {
            if (BubbleShowsAsk && _bubble.IsOpen) _bubble.SetStatus(text, tone);
            if (PanelShowsAsk) _panel.SetStatus(text);
        };
        Ask.Captured += content =>
        {
            if (_askTranscript == null) return;
            var source = string.IsNullOrWhiteSpace(content.SourceApp) ? "" : $" from {Pretty(content.SourceApp)}";
            _askTranscript.Subtitle = content.IsImage
                ? (content.Origin == "snip" ? "Snipped screen region" : "Selected image") + source
                : $"{content.Text.Length:N0} characters{source}";
            _askTranscript.SourcePreview = content.IsImage ? null : Preview(content.Text);
            _askTranscript.Touch();
        };
        Ask.ChipsOffered += chips =>
        {
            _surfaceOwner = "ask";
            _bubble.Begin(BubbleKind.Ask, "Ask Luma", "What should I do with it?", showStop: false);
            _bubble.ShowChips(chips);
            _bubble.ScheduleHide(30000); // a pending choice never lingers forever
            PetActivity = PetState.Idle;
            Pet?.SetActivity(PetActivity);
        };
        Ask.AnswerStarted += followUp =>
        {
            if (_askTranscript == null) return;
            if (followUp != null) _askTranscript.Add("user", followUp).Done = true;
            _askAnswer = _askTranscript.Add("assistant");
            _askTranscript.Streaming = true;
            _askTranscript.Touch();
            _awaitingCustom = false;
            if (PanelShowsAsk)
            {
                // A follow-up from the panel streams in the panel; no second surface.
                _panel.HideChips();
                _panel.SetStatus("Answering…");
            }
            else
            {
                _surfaceOwner = "ask";
                if (_bubble.Kind != BubbleKind.Ask || !_bubble.IsOpen) _bubble.Begin(BubbleKind.Ask, _askTranscript.Title, "Thinking…", showStop: true);
                _bubble.HideChips();
                _bubble.HideInput();
                _bubble.SetStatus("Thinking…", "working");
                if (followUp != null) _bubble.SetUserLine(followUp);
                _bubble.BeginAnswer();
                _bubble.SetStopVisible(true);
            }
            Pet?.SetAskBusy(true);
            PetActivity = PetState.Thinking;
            Pet?.SetActivity(PetActivity);
        };
        Ask.LabelDecided += label =>
        {
            if (_askAnswer != null) _askAnswer.Label = label;
            if (_askTranscript != null && _askTranscript.Entries.Count(e => e.Role == "assistant") <= 1) _askTranscript.Title = "Ask Luma · " + label;
            if (BubbleShowsAsk) _bubble.SetTitle("Ask Luma · " + label);
            _askTranscript?.Touch();
        };
        Ask.AnswerDelta += delta =>
        {
            if (_askAnswer == null) return;
            _askAnswer.Text.Append(delta);
            _askTranscript.Touch();
            if (BubbleShowsAsk && !PanelShowsAsk)
            {
                if (_askAnswer.Text.Length == delta.Length) _bubble.SetStatus("Answering…", "working");
                _bubble.AppendAnswer(delta);
            }
            if (PetActivity != PetState.Speaking) { PetActivity = PetState.Speaking; Pet?.SetActivity(PetActivity); }
        };
        Ask.AnswerFinished += (ok, error) =>
        {
            Pet?.SetAskBusy(false);
            if (_askTranscript != null)
            {
                _askTranscript.Streaming = false;
                if (_askAnswer != null) _askAnswer.Done = true;
                if (!ok && _askAnswer?.Text.Length is null or 0) _askTranscript.Add("status", error);
                _askTranscript.Touch();
            }
            PetActivity = Voice.Active ? PetActivity : PetState.Idle;
            Pet?.SetActivity(PetActivity);
            var canInsert = ok && Ask.Content is { IsImage: false } c && c.SourceWindow != IntPtr.Zero && IsWindow(c.SourceWindow);
            if (PanelShowsAsk)
            {
                _panel.Bind(_askTranscript, canInsert, canFollowUp: true);
                _panel.SetStatus(ok ? "Done. Copy it, insert it, or ask a follow-up." : "Couldn't answer. " + error);
            }
            if (!ok)
            {
                Pet?.Play(PetAction.Surprise);
                if (BubbleShowsAsk && _bubble.IsOpen)
                {
                    _bubble.SetStatus("Couldn't answer", "error");
                    if (string.IsNullOrEmpty(_bubble.FullText)) _bubble.AppendAnswer(error);
                    _bubble.CompleteAnswer(lingerMs: 5000);
                }
                else if (!PanelShowsAsk) Notice("Ask Luma", error, "error", 5000);
                return;
            }
            if (BubbleShowsAsk && !PanelShowsAsk)
            {
                _bubble.SetStatus(canInsert ? "Done · Copy, Insert or expand" : "Done · Copy or expand", "done");
                _bubble.SetInsertVisible(canInsert);
                _bubble.CompleteAnswer(lingerMs: ReadingTimeMs(_askAnswer?.Text.ToString()));
            }
            Pet?.Play(PetAction.Jump);
        };
        Ask.Cancelled += () =>
        {
            Pet?.SetAskBusy(false);
            if (!Voice.Active) { PetActivity = PetState.Idle; Pet?.SetActivity(PetActivity); }
            if (_askTranscript != null) { _askTranscript.Streaming = false; _askTranscript.Touch(); }
            if (PanelShowsAsk) _panel.SetStatus("Stopped.");
            if (BubbleShowsAsk && _bubble.IsOpen)
            {
                if (string.IsNullOrEmpty(_bubble.FullText)) _bubble.FadeAway();
                else { _bubble.SetStatus("Stopped", "info"); _bubble.CompleteAnswer(lingerMs: 2500); }
            }
            else if (BubbleShowsAsk) _bubble.FadeAway();
        };
    }

    private async Task OnChipAsync(string id)
    {
        if (id != "custom")
        {
            _bubble.HideChips();
            _panel.HideChips();
            await Ask.ChooseAsync(id);
            return;
        }
        if (Store.Current.Ask.CustomInput == CustomInstructionInput.Voice && Hub.HasUsableKey(ProviderId.Gemini) | Hub.HasUsableKey(ProviderId.OpenAI))
        {
            _bubble.HideChips();
            _bubble.CancelHide();
            _bubble.SetStatus("Say what you'd like me to do…", "listening");
            Pet?.SetActivity(PetState.Listening);
            try
            {
                var wav = await QuickRecorder.RecordAsync(Store.Current.Engine.MicrophoneDevice, Lifetime);
                if (wav == null) { _bubble.SetStatus("I didn't hear anything. Type it instead?", "info"); _awaitingCustom = true; _bubble.ShowInput("Tell me what to do with it…"); return; }
                _bubble.SetStatus("Got it, thinking…", "working");
                var instruction = await Hub.TranscribeAsync(wav, Lifetime);
                if (string.IsNullOrWhiteSpace(instruction)) { _awaitingCustom = true; _bubble.ShowInput("Tell me what to do with it…"); return; }
                _bubble.SetUserLine(instruction);
                await Ask.ChooseAsync("custom", instruction);
            }
            catch (Exception ex)
            {
                _bubble.SetStatus(ex is ProviderException pe ? pe.Message : "The microphone isn't available. Type it instead.", "error");
                _awaitingCustom = true;
                _bubble.ShowInput("Tell me what to do with it…");
            }
            return;
        }
        _awaitingCustom = true;
        _bubble.HideChips();
        _bubble.CancelHide();
        _bubble.SetStatus("What should I do with it?", "info");
        _bubble.ShowInput("Tell me what to do with it…");
    }

    private void OnBubbleSubmit(string text)
    {
        if (_surfaceOwner == "ask")
        {
            _bubble.HideInput();
            _bubble.SetUserLine(text);
            if (_awaitingCustom) { _awaitingCustom = false; _ = Ask.ChooseAsync("custom", text); }
            else _ = Ask.FollowUpAsync(text);
            return;
        }
        _surfaceOwner = "voice";
        _voiceTranscript.Add("user", text).Done = true;
        _bubble.SetUserLine(text);
        _bubble.BeginAnswer();
        _ = Voice.SendTypedAsync(text);
    }

    private void CopyCurrent()
    {
        var text = _surfaceOwner switch
        {
            "ask" => _askTranscript?.LastAssistant?.Text.ToString(),
            "voice" => _voiceTranscript.LastAssistant?.Text.ToString(),
            _ => _bubble.FullText,
        };
        if (SelectionCapture.CopyToClipboard(Markdown.PlainText(text))) _bubble.SetStatus("Copied to the clipboard", "done");
    }

    private async Task InsertAskAsync()
    {
        var content = Ask.Content;
        var text = _askTranscript?.LastAssistant?.Text.ToString();
        if (content == null || string.IsNullOrWhiteSpace(text)) return;
        var ok = await SelectionCapture.InsertAsync(content.SourceWindow, Markdown.PlainText(text), Lifetime);
        var message = ok ? "Inserted into " + Pretty(content.SourceApp) : "Couldn't switch back to the original window. Use Copy instead.";
        if (BubbleShowsAsk && _bubble.IsOpen) _bubble.SetStatus(message, ok ? "done" : "error");
        _panel.SetStatus(message);
    }

    private void ExpandCurrent()
    {
        var transcript = _surfaceOwner == "ask" ? _askTranscript : _voiceTranscript;
        ShowTranscript(transcript ?? _lastTranscript);
        _bubble.FadeAway(); // the panel takes over; no duplicate surfaces
    }

    /// <summary>Tray → "Show last answer": the most recent Ask result or conversation, on demand.</summary>
    public void ShowLastAnswer()
    {
        var transcript = _lastTranscript ?? (_voiceTranscript.Entries.Count > 0 ? _voiceTranscript : null);
        if (transcript == null || transcript.Entries.Count == 0)
        {
            Notice("Luma", "There's no answer to show yet.", "info", 2500);
            return;
        }
        ShowTranscript(transcript);
    }

    private void ShowTranscript(Transcript transcript)
    {
        if (transcript == null) return;
        _panelTranscript = transcript;
        var canInsert = transcript.Kind == "ask" && Ask.Content is { IsImage: false } c && c.SourceWindow != IntPtr.Zero && IsWindow(c.SourceWindow) && !transcript.Streaming;
        _panel.Bind(transcript, canInsert, canFollowUp: true);
        _panel.HideChips();
        _panel.SetInputHint(transcript.Kind == "ask" ? "Ask a follow-up…" : "Type to continue the conversation…");
        _panel.SetStatus(transcript.Kind == "ask" ? "Ask a follow-up about the same selection." : "Type to continue the conversation.");
        _panel.ShowNear(BubbleAnchor());
    }

    private void StopCurrent()
    {
        if (Ask.Busy || _askTranscript?.Streaming == true) { Ask.Cancel(); return; }
        if (_surfaceOwner == "voice" || Voice.Active) _ = Voice.StopAsync();
    }

    private byte[] CaptureHidingLuma(Func<byte[]> capture)
    {
        var hidden = new List<Window>();
        foreach (var w in new Window[] { Pet, _bubble, _effects, _panel, _taskPanel, _home, _quick })
        {
            if (w?.IsVisible != true) continue;
            w.Hide();
            hidden.Add(w);
        }
        try { return capture(); }
        finally
        {
            foreach (var w in hidden)
            {
                var activated = w.ShowActivated;
                w.ShowActivated = false;
                w.Show();
                w.ShowActivated = activated;
            }
        }
    }

    private static string Preview(string text)
    {
        var one = string.Join(" ", (text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length <= 320 ? one : one[..320] + "…";
    }

    private static string Pretty(string app) => app?.ToLowerInvariant() switch
    {
        "chrome" => "Chrome",
        "msedge" => "Edge",
        "winword" => "Word",
        "outlook" or "olk" => "Outlook",
        "notepad" => "Notepad",
        "code" => "VS Code",
        null or "" => "the app",
        _ => app,
    };

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
}

/// <summary>One-shot UI-thread delay without creating timers per call.</summary>
internal sealed class DispatcherTimerLite
{
    private readonly System.Windows.Threading.DispatcherTimer _timer;
    private Action _action;

    public DispatcherTimerLite(System.Windows.Threading.Dispatcher dispatcher)
    {
        _timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, dispatcher);
        _timer.Tick += (_, _) => { _timer.Stop(); var a = _action; _action = null; a?.Invoke(); };
    }

    public void Run(int ms, Action action)
    {
        _timer.Stop();
        _action = action;
        _timer.Interval = TimeSpan.FromMilliseconds(ms);
        _timer.Start();
    }
}
