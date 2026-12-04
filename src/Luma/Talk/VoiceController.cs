using System.Text;
using System.Windows.Threading;
using KeyboardWtf.Models;
using KeyboardWtf.Services;
using Luma.Core;
using Luma.Providers;

namespace Luma.Talk;

public enum VoicePhase { Off, Connecting, Listening, Thinking, Working, Speaking, Error }

/// <summary>
/// Talk to Jarvis: wraps the reused keyboard.wtf Gemini Live engine. Owns the voice-session
/// lifecycle only (never Ask or Kiro). One key is pinned per session (affinity); on a definite
/// key rejection the next healthy key is tried before any conversation starts; a 404 model
/// falls back along the proven chain; rate limits honour the pool cooldown.
/// </summary>
public sealed class VoiceController
{
    private readonly GeminiLiveConversationService _live;
    private readonly JarvisToolRouter _router;
    private readonly ProviderHub _hub;
    private readonly SettingsStore _store;
    private readonly Dispatcher _ui;
    private ProviderHub.LiveLease _lease;
    private int? _connectStatus;
    private bool _starting;
    private bool _assistantOpen;
    private string _typedEcho;
    private DateTime _typedAtUtc;
    private readonly StringBuilder _echo = new();

    public VoiceController(GeminiLiveConversationService live, JarvisToolRouter router, ProviderHub hub, SettingsStore store, Dispatcher ui)
    {
        _live = live;
        _router = router;
        _hub = hub;
        _store = store;
        _ui = ui;
        _live.UserTranscriptReceived += t => Post(() => OnUser(t));
        _live.AssistantTranscriptReceived += t => Post(() => OnAssistant(t));
        _live.AssistantTurnCompleted += () => Post(OnTurnDone);
        _live.UserInterrupted += () => Post(OnInterrupted);
        _live.ToolStarted += n => Post(() => SetPhase(VoicePhase.Working, JarvisToolRouter.HumanizeTool(n)));
        _live.ToolFinished += (n, ok) => Post(() => ToolFinished?.Invoke(n, ok));
        _live.SessionActiveChanged += a => Post(() => OnSession(a));
        _live.ConnectFailed += (status, _) => _connectStatus = status;
        _live.MicrophoneUnavailable += m => Post(() => Problem?.Invoke("Your microphone isn't available, so this is a typed conversation. Check Windows microphone privacy settings."));
        KeyboardWtfState.UiChanged += (phase, title, detail) => Post(() => OnEngineUi(phase, title, detail));
    }

    public event Action<VoicePhase, string> PhaseChanged;
    public event Action<string> UserDelta;
    public event Action AssistantStarted;
    public event Action<string> AssistantDelta;
    public event Action<bool> AssistantDone;
    public event Action<string> Problem;
    public event Action SessionStarted;
    public event Action SessionEnded;
    public event Action<string, bool> ToolFinished;

    public VoicePhase Phase { get; private set; } = VoicePhase.Off;
    public bool Active => _starting || _live.IsStarting || _live.IsActive;
    public bool MicrophoneLive => _live.MicrophoneLive;
    public string ActiveModel { get; private set; }

    private void Post(Action action) => _ui.BeginInvoke(action);

    public Task ToggleAsync() => Active ? StopAsync() : StartAsync(microphone: true);

    public async Task StartAsync(bool microphone)
    {
        if (Active) return;
        _starting = true;
        SetPhase(VoicePhase.Connecting, "Connecting…");
        try
        {
            var chain = ModelChain(_store.Current.Voice.LiveModel);
            var modelIndex = 0;
            var tried = new HashSet<string>();
            var maxAttempts = Math.Max(1, _store.Current.Provider(ProviderId.Gemini).Keys.Count) + chain.Count;
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                ProviderHub.LiveLease lease;
                try { lease = _hub.AcquireLive(ProviderId.Gemini, tried); }
                catch (ProviderException ex)
                {
                    Problem?.Invoke(ex.Message);
                    SetPhase(VoicePhase.Error, ex.Message);
                    return;
                }
                _lease = lease;
                KeyboardWtfState.GeminiApiKey = lease.Secret;
                GeminiLiveConversationService.Model = chain[modelIndex];
                _live.MicrophoneOnStart = microphone;
                ApplyMute();
                _connectStatus = null;
                await _live.StartAsync();
                if (_live.IsActive)
                {
                    ActiveModel = chain[modelIndex];
                    _hub.ReportLiveSuccess(lease);
                    Log.Info($"Voice session started on {ActiveModel}");
                    SessionStarted?.Invoke();
                    SetPhase(VoicePhase.Listening, _live.MicrophoneLive ? "Listening…" : "Type a message");
                    return;
                }
                var status = _connectStatus;
                _hub.ReportLiveFailure(lease, status);
                if (status is 401 or 403)
                {
                    tried.Add(lease.KeyId);
                    continue; // definite key rejection before any audio: try the next key
                }
                if (status == 404 && modelIndex < chain.Count - 1)
                {
                    modelIndex++;
                    Problem?.Invoke($"{chain[modelIndex - 1]} isn't available to your key, so I'm using {chain[modelIndex]}.");
                    continue;
                }
                if (status == 429 && _hub.Pool(ProviderId.Gemini).KeysAreSeparateProjects)
                {
                    tried.Add(lease.KeyId);
                    continue;
                }
                break;
            }
            ClearKey();
            if (Phase is not VoicePhase.Error)
                SetPhase(VoicePhase.Error, "Couldn't start the conversation. Check your connection and Gemini keys.");
        }
        finally
        {
            _starting = false;
            if (!_live.IsActive && Phase != VoicePhase.Error) SetPhase(VoicePhase.Off, "");
        }
    }

    public async Task StopAsync()
    {
        if (!Active) return;
        try { await _live.StopAsync(); }
        catch (Exception ex) { Log.Warn("Voice stop: " + ex.GetType().Name); }
        ClearKey();
        SetPhase(VoicePhase.Off, "");
    }

    /// <summary>Typed input: starts a text-only session when none is running.</summary>
    public async Task SendTypedAsync(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return;
        if (!_live.IsActive) await StartAsync(microphone: false);
        if (!_live.IsActive) return;
        _typedEcho = text;
        _typedAtUtc = DateTime.UtcNow;
        _echo.Clear();
        _router.TryPreRouteJarvisTranscript(text, fromLocalTextSubmission: true);
        try
        {
            await _live.SendTextTurnAsync(text.Length <= 4000 ? text : text[..4000]);
            SetPhase(VoicePhase.Thinking, "Thinking…");
        }
        catch (Exception ex)
        {
            Problem?.Invoke("Couldn't send that message: " + ex.Message);
        }
    }

    public void ApplyMute() => _live.SetOutputMuted(!_store.Current.Voice.SpeakReplies);

    // ------------------------------------------------------------------ engine events

    private void OnUser(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (_typedEcho != null && DateTime.UtcNow - _typedAtUtc < TimeSpan.FromSeconds(12))
        {
            _echo.Append(text);
            if (Normalize(_typedEcho).StartsWith(Normalize(_echo.ToString()), StringComparison.Ordinal)) return; // echo of typed text
            text = _echo.ToString();
            _typedEcho = null;
        }
        if (_assistantOpen)
        {
            _assistantOpen = false;
            AssistantDone?.Invoke(true);
        }
        UserDelta?.Invoke(text);
    }

    private void OnAssistant(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return;
        _typedEcho = null;
        if (!_assistantOpen)
        {
            _assistantOpen = true;
            AssistantStarted?.Invoke();
        }
        AssistantDelta?.Invoke(delta);
    }

    private void OnTurnDone()
    {
        if (_assistantOpen)
        {
            _assistantOpen = false;
            AssistantDone?.Invoke(false);
        }
        if (_live.IsActive) SetPhase(VoicePhase.Listening, _live.MicrophoneLive ? "Listening…" : "Type a message");
    }

    private void OnInterrupted()
    {
        if (!_assistantOpen) return;
        _assistantOpen = false;
        AssistantDone?.Invoke(true);
    }

    private void OnSession(bool active)
    {
        if (active || _starting) return;
        if (_assistantOpen)
        {
            _assistantOpen = false;
            AssistantDone?.Invoke(true);
        }
        ClearKey();
        if (Phase != VoicePhase.Error) SetPhase(VoicePhase.Off, "");
        SessionEnded?.Invoke();
    }

    private void OnEngineUi(VoiceUiPhase phase, string title, string detail)
    {
        if (!Active && phase != VoiceUiPhase.Error) return;
        switch (phase)
        {
            case VoiceUiPhase.Thinking:
                SetPhase(_live.IsActive ? VoicePhase.Thinking : VoicePhase.Connecting, detail);
                break;
            case VoiceUiPhase.Listening when title != "You":
                SetPhase(VoicePhase.Listening, _live.MicrophoneLive ? "Listening…" : "Type a message");
                break;
            case VoiceUiPhase.Executing:
                SetPhase(VoicePhase.Working, detail);
                break;
            case VoiceUiPhase.Speaking:
                if (Phase != VoicePhase.Speaking) SetPhase(VoicePhase.Speaking, "Speaking");
                break;
            case VoiceUiPhase.Error:
                if (!Active && !string.IsNullOrWhiteSpace(detail)) Problem?.Invoke(Friendly(detail));
                else if (Active && !string.IsNullOrWhiteSpace(detail)) Problem?.Invoke(Friendly(detail));
                break;
        }
    }

    private void SetPhase(VoicePhase phase, string detail)
    {
        Phase = phase;
        PhaseChanged?.Invoke(phase, detail ?? "");
    }

    private void ClearKey()
    {
        _lease = null;
        KeyboardWtfState.GeminiApiKey = null;
    }

    private static string Friendly(string detail) =>
        detail.Replace("Press the Jarvis shortcut to reconnect.", "Press the mic or the Talk shortcut to reconnect.");

    internal static IReadOnlyList<string> ModelChain(string selected) => selected switch
    {
        "gemini-4-live" => new[] { "gemini-4-live", "gemini-3.8-live", "gemini-3.1-flash-live-preview" },
        "gemini-3.1-flash-live-preview" => new[] { "gemini-3.1-flash-live-preview" },
        _ => new[] { "gemini-3.8-live", "gemini-3.1-flash-live-preview" },
    };

    private static string Normalize(string s) =>
        new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
