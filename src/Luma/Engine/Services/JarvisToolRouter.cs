namespace KeyboardWtf.Services;

using System.Text.Json;
using System.Text.RegularExpressions;
using KeyboardWtf.Models;
using KeyboardWtf.Services.BrowserAutomationV2;

// Luma: derived from keyboard.wtf CommandRegistry (commit 877cf74). Only the Jarvis tool
// path is retained: transcript pre-routing for deterministic browser commands, tool
// dispatch, browser-automation start/status/control and result logging. Dictation,
// Smart Writing, destinations and voice-note code are removed because Luma has exactly two
// primary shortcuts (Talk and Ask). Luma-owned tools (Kiro, focus) are dispatched through
// the HostTools hook so this engine file does not depend on Luma types.
public sealed class JarvisToolRouter
{
    private readonly NotificationService _notifications;
    private readonly JarvisAutomationService _automation;
    private readonly JarvisActionHistoryService _history;
    private readonly BrowserAutomationCoordinator _browserAutomation;
    private readonly object _browserPreRouteLock = new();
    private BrowserPreRouteReceipt _browserPreRouteReceipt;
    private string _awaitingLocalTextEcho = "";
    private DateTime _awaitingLocalTextEchoUtc;
    private bool _browserPreRouteOwnsCurrentTurn;
    private string _latestJarvisUserTurn = "";
    private DateTime _latestJarvisUserTurnUtc;

    public JarvisToolRouter(
        NotificationService notifications,
        JarvisAutomationService automation,
        JarvisActionHistoryService history,
        BrowserAutomationCoordinator browserAutomation)
    {
        _notifications = notifications;
        _automation = automation;
        _history = history;
        _browserAutomation = browserAutomation;
    }

    /// <summary>Luma: host-owned tools (delegate_to_kiro, kiro_job_*, luma_focus). Returns null when unknown.</summary>
    public Func<string, JsonElement, CancellationToken, Task<Dictionary<string, object>>> HostTools { get; set; }

    public static readonly HashSet<string> HostToolNames = new(StringComparer.Ordinal)
    {
        "delegate_to_kiro", "kiro_job_status", "kiro_job_control", "luma_focus",
    };

    public void ObserveJarvisTranscript(string text) =>
        TryPreRouteJarvisTranscript(text);

    public bool TryPreRouteJarvisTranscript(string text, bool fromLocalTextSubmission = false)
    {
        _automation?.ObserveUserTranscript(text);
        var userTurn = (text ?? "").Trim();
        if (userTurn.Length == 0)
            return false;

        // Text turns are first pre-routed locally, then echoed by Gemini Live
        // as input transcription. Reuse that one receipt for the echo so a
        // click/tab switch/browser start is never performed twice.
        lock (_browserPreRouteLock)
        {
            var now = DateTime.UtcNow;
            if (!fromLocalTextSubmission
                && _browserPreRouteReceipt?.IsEchoOf(userTurn, now) == true
                && !string.IsNullOrWhiteSpace(_awaitingLocalTextEcho)
                && now - _awaitingLocalTextEchoUtc <= TimeSpan.FromSeconds(12))
            {
                _awaitingLocalTextEcho = "";
                _browserPreRouteOwnsCurrentTurn = true;
                _latestJarvisUserTurn = BrowserAutomationText.Truncate(userTurn, 4000);
                _latestJarvisUserTurnUtc = now;
                return true;
            }

            _browserPreRouteOwnsCurrentTurn = false;
            _browserPreRouteReceipt = null;
            _latestJarvisUserTurn = BrowserAutomationText.Truncate(userTurn, 4000);
            _latestJarvisUserTurnUtc = now;
            if (fromLocalTextSubmission)
            {
                _awaitingLocalTextEcho = userTurn;
                _awaitingLocalTextEchoUtc = now;
            }
            else
            {
                _awaitingLocalTextEcho = "";
            }
        }

        if (_browserAutomation != null
            && JarvisAutomationService.TryGetBrowserTabSelection(text, out var tabSelection, out var tabDescription))
        {
            var ok = false;
            var message = "";
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                var receipt = _browserAutomation.ActivateExistingTabAsync(tabSelection, timeout.Token).GetAwaiter().GetResult();
                ok = receipt.Ok;
                message = receipt.Ok
                    ? $"Switched to {tabDescription} in the existing Chrome window."
                    : string.IsNullOrWhiteSpace(receipt.Error) ? "Chrome did not confirm the requested tab." : receipt.Error;
            }
            catch (Exception ex)
            {
                message = ex is OperationCanceledException ? "Chrome did not confirm the tab switch in time." : ex.Message;
            }

            lock (_browserPreRouteLock)
            {
                _browserPreRouteReceipt = new BrowserPreRouteReceipt
                {
                    UserTurn = userTurn, ToolName = "browser_action", Ok = ok, Message = message,
                };
                _browserPreRouteOwnsCurrentTurn = true;
            }
            AppLog.Info($"Browser Helper tab selection: ok={ok} selection={tabSelection}");
            return true;
        }

        if (_automation != null && JarvisAutomationService.IsDirectBrowserShortcutRequest(text))
        {
            var shortcut = _automation.ExecuteBrowserShortcut(text);
            var ok = shortcut.TryGetValue("ok", out var value) && value is bool success && success;
            var message = shortcut.TryGetValue("message", out var detail) ? detail?.ToString() ?? "" : "";
            lock (_browserPreRouteLock)
            {
                _browserPreRouteReceipt = new BrowserPreRouteReceipt
                {
                    UserTurn = userTurn, ToolName = "browser_action", Ok = ok, Message = message,
                };
                _browserPreRouteOwnsCurrentTurn = true;
            }
            AppLog.Info($"Deterministic browser shortcut pre-route: ok={ok}");
            return true;
        }

        if (_browserAutomation == null || string.IsNullOrWhiteSpace(text))
            return false;

        // A running browser task does not own the whole conversation.
        var active = _browserAutomation.Snapshot();
        if (active.CanCancel)
            return false;

        var classification = _browserAutomation.Classify(text);
        if (classification.Decision != BrowserAutomationDecision.BrowserAutomation)
            return false;

        var result = _browserAutomation.Start(userTurn);
        if (!result.Started || string.IsNullOrWhiteSpace(result.TaskId))
            return false;

        lock (_browserPreRouteLock)
        {
            _browserPreRouteReceipt = new BrowserPreRouteReceipt
            {
                UserTurn = userTurn, ToolName = "browser_automation", Ok = true, Started = true,
                TaskId = result.TaskId, Message = result.Message,
            };
            _browserPreRouteOwnsCurrentTurn = true;
        }
        AppLog.Info($"Browser pre-route: task={result.TaskId} started={result.Started}");
        return true;
    }

    public async Task<Dictionary<string, object>> ExecuteJarvisToolAsync(string name, JsonElement args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var toolName = (name ?? "").Trim();
        KeyboardWtfState.SetUi(VoiceUiPhase.Executing, KeyboardWtfState.AssistantName, HumanizeTool(toolName));

        try
        {
            if (HostToolNames.Contains(toolName) && HostTools != null)
            {
                var hosted = await HostTools(toolName, args, token);
                if (hosted != null)
                {
                    LogJarvisResult(toolName, hosted);
                    return hosted;
                }
            }

            if (TryGetPreRoutedToolResult(toolName, out var preRoutedResult))
                return preRoutedResult;

            if (ShouldBlockCompetingToolForPreRoutedBrowserTurn(toolName))
                return ToolResult(false, "This user turn is already owned by Browser Automation. No generic active-window or desktop action was sent.");

            if (toolName == "browser_automation")
                return StartBrowserAutomation(args);
            if (toolName == "browser_automation_status")
                return BrowserAutomationStatus();
            if (toolName == "browser_automation_control")
                return await ControlBrowserAutomationAsync(args);
            if (toolName == "browser_action"
                && _browserAutomation != null
                && JarvisAutomationService.TryGetBrowserTabSelection(GetString(args, "action"), out var tabSelection, out var tabDescription))
            {
                var receipt = await _browserAutomation.ActivateExistingTabAsync(tabSelection, token);
                return ToolResult(receipt.Ok, receipt.Ok
                    ? $"Switched to {tabDescription} in the existing Chrome window."
                    : string.IsNullOrWhiteSpace(receipt.Error) ? "Chrome did not confirm the requested tab." : receipt.Error);
            }

            return _automation == null
                ? ToolResult(false, $"{toolName} is not a supported Luma action yet.", supported: false)
                : await _automation.ExecuteAsync(toolName, args, token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Warning(ex, $"Luma tool failed: {toolName}");
            KeyboardWtfState.SetUi(VoiceUiPhase.Error, "Action failed", ex.Message);
            return ToolResult(false, ex.Message);
        }
    }

    public Task CancelBrowserTaskAsync(string reason) =>
        _browserAutomation?.CancelAsync(reason) ?? Task.CompletedTask;

    private bool ShouldBlockCompetingToolForPreRoutedBrowserTurn(string toolName)
    {
        lock (_browserPreRouteLock)
        {
            if (!_browserPreRouteOwnsCurrentTurn)
                return false;
            return _browserPreRouteReceipt?.BlocksCompetingTool(toolName, DateTime.UtcNow)
                ?? !IsBrowserTaskLifecycleTool(toolName);
        }
    }

    internal static bool IsBrowserTaskLifecycleTool(string toolName) =>
        (toolName ?? "").Trim() is "browser_automation" or "browser_automation_status" or "browser_automation_control";

    private Dictionary<string, object> StartBrowserAutomation(JsonElement args)
    {
        if (_browserAutomation == null)
            return ToolResult(false, "Browser Automation is unavailable.", supported: false);

        var request = ResolveBrowserAutomationTask(GetString(args, "task"), RecentJarvisUserTurn());
        var result = _browserAutomation.Start(request);
        var lifecycleState = result.Started ? "starting" : NormalizeBrowserTaskState(_browserAutomation.Snapshot());
        return new Dictionary<string, object>
        {
            ["ok"] = result.Started,
            ["started"] = result.Started,
            ["state"] = lifecycleState,
            ["supported"] = true,
            ["needs_clarification"] = result.NeedsClarification,
            ["needs_consent"] = result.NeedsConsent,
            ["task_id"] = result.TaskId,
            ["message"] = result.Message,
            ["routing_reason"] = result.RoutingReason,
            ["lifecycle_note"] = "This response describes only this invocation. For any later browser request, call browser_automation again; do not assume this task is still active.",
        };
    }

    private string RecentJarvisUserTurn()
    {
        lock (_browserPreRouteLock)
        {
            return DateTime.UtcNow - _latestJarvisUserTurnUtc <= TimeSpan.FromSeconds(60) ? _latestJarvisUserTurn : "";
        }
    }

    internal static string ResolveBrowserAutomationTask(string modelTask, string latestUserTurn)
    {
        var model = BrowserAutomationText.Truncate((modelTask ?? "").Trim(), 4000);
        var user = BrowserAutomationText.Truncate((latestUserTurn ?? "").Trim(), 4000);
        if (user.Length == 0)
            return model;
        // The raw user turn is the authoritative task contract, except for a short
        // context-only acknowledgement whose task the model must resolve.
        if (Regex.IsMatch(user,
            @"^\s*(?:yes[, ]*)?(?:please\s+)?(?:do (?:it|that)|go ahead|proceed|continue|resume|same as before|try again)\s*[.!?]*\s*$",
            RegexOptions.IgnoreCase))
            return model;
        return user;
    }

    private bool TryGetPreRoutedToolResult(string toolName, out Dictionary<string, object> result)
    {
        lock (_browserPreRouteLock)
        {
            var receipt = _browserPreRouteReceipt;
            if (receipt?.AppliesTo(toolName, DateTime.UtcNow) != true)
            {
                result = null;
                return false;
            }

            if (string.Equals(toolName, "browser_automation", StringComparison.Ordinal))
            {
                result = new Dictionary<string, object>
                {
                    ["ok"] = receipt.Ok,
                    ["started"] = receipt.Started,
                    ["state"] = receipt.Started ? "starting" : "idle",
                    ["supported"] = true,
                    ["needs_clarification"] = false,
                    ["task_id"] = receipt.TaskId,
                    ["message"] = receipt.Message,
                    ["routing_reason"] = "The local transcript router already started this exact browser task.",
                    ["lifecycle_note"] = "A browser task is started, not completed. Use browser_automation_status for live progress.",
                };
                return true;
            }

            result = ToolResult(receipt.Ok, receipt.Message, supported: true,
                detail: "The verified local browser command was already executed once for this user turn.");
            return true;
        }
    }

    private Dictionary<string, object> BrowserAutomationStatus()
    {
        if (_browserAutomation == null)
            return ToolResult(false, "Browser Automation is unavailable.", supported: false);

        var status = _browserAutomation.Snapshot();
        var helper = _browserAutomation.HelperStatus;
        return new Dictionary<string, object>
        {
            ["ok"] = true,
            ["task_id"] = status.TaskId,
            ["state"] = NormalizeBrowserTaskState(status),
            ["detail_state"] = status.State.ToString(),
            ["is_active"] = status.CanCancel,
            ["current_action"] = status.CurrentAction,
            ["current_domain"] = status.CurrentDomain,
            ["current_tab_title"] = status.CurrentTabTitle,
            ["elapsed_seconds"] = status.StartedUtc == default ? 0 : Math.Max(0, (int)(DateTime.UtcNow - status.StartedUtc).TotalSeconds),
            ["can_pause"] = status.CanPause,
            ["can_resume"] = status.CanResume,
            ["can_cancel"] = status.CanCancel,
            ["vision_recovery"] = status.VisionRecovery,
            ["result"] = status.ResultSummary,
            ["last_error"] = status.LastError,
            ["helper_connected"] = helper.CommandChannelReady,
        };
    }

    internal static string NormalizeBrowserTaskState(BrowserAutomationSnapshot snapshot)
    {
        if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.TaskId))
            return "idle";
        return snapshot.State switch
        {
            BrowserTaskState.Queued => "starting",
            BrowserTaskState.Paused or BrowserTaskState.NeedsUserAction => "paused",
            BrowserTaskState.Completed or BrowserTaskState.CompletedWithNote => "completed",
            BrowserTaskState.Cancelled => "cancelled",
            BrowserTaskState.Partial or BrowserTaskState.Blocked or BrowserTaskState.Failed => "failed",
            _ => "running",
        };
    }

    private async Task<Dictionary<string, object>> ControlBrowserAutomationAsync(JsonElement args)
    {
        if (_browserAutomation == null)
            return ToolResult(false, "Browser Automation is unavailable.", supported: false);

        var action = (GetString(args, "action") ?? "").Trim().ToLowerInvariant();
        var guidance = GetString(args, "guidance");
        var ok = action switch
        {
            "pause" => _browserAutomation.Pause(),
            "resume" => _browserAutomation.Resume(),
            "cancel" => await _browserAutomation.CancelAsync(),
            "guide" => AddGuidance(guidance),
            _ => false,
        };
        return new Dictionary<string, object>
        {
            ["ok"] = ok,
            ["message"] = ok ? $"Browser automation {action} accepted." : "No active browser task accepted that control command.",
            ["status"] = BrowserAutomationStatus(),
        };
    }

    private bool AddGuidance(string guidance)
    {
        if (string.IsNullOrWhiteSpace(guidance))
            return false;
        var accepted = _browserAutomation.TryAddTaskGuidance(guidance, out var reason);
        if (!accepted)
            AppLog.Info($"Browser task guidance rejected: {reason}");
        return accepted;
    }

    internal static Dictionary<string, object> ToolResult(
        bool ok, string message, bool supported = true, bool needsClarification = false, string detail = null) => new()
    {
        ["ok"] = ok,
        ["supported"] = supported,
        ["needs_clarification"] = needsClarification,
        ["message"] = message ?? "",
        ["detail"] = detail ?? "",
    };

    internal static string GetString(JsonElement args, string property)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(property, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.ToString(),
            _ => null,
        };
    }

    public static string HumanizeTool(string toolName) => toolName switch
    {
        "open_app" => "Opening app",
        "open_url" => "Opening website",
        "open_folder" => "Opening folder",
        "open_path" => "Opening file or folder",
        "window_action" => "Controlling window",
        "browser_action" => "Controlling browser",
        "browser_automation" => "Starting browser automation",
        "browser_automation_status" => "Checking browser automation",
        "browser_automation_control" => "Controlling browser automation",
        "web_search" => "Searching the web",
        "get_desktop_context" => "Reading desktop context",
        "get_clipboard_text" => "Reading clipboard",
        "get_selected_text" => "Reading selected text",
        "replace_selected_text" => "Replacing selected text",
        "type_text" => "Typing text",
        "press_key" => "Pressing key",
        "search_files" => "Searching files",
        "save_note" => "Saving note",
        "add_todo" => "Adding to-do",
        "list_todos" => "Reading to-do list",
        "complete_todo" => "Completing to-do",
        "set_timer" => "Setting timer",
        "cancel_timer" => "Cancelling timer",
        "list_timers" => "Checking timers",
        "system_control" => "Changing system setting",
        "system_status" => "Checking system status",
        "play_media" => "Opening media",
        "open_service_page" => "Opening service page",
        "open_camera" => "Opening camera",
        "take_screenshot" => "Taking screenshot",
        "inspect_screen" => "Looking at your screen",
        "virtual_desktop_action" => "Controlling virtual desktop",
        "windows_recording_action" => "Sending recording shortcut",
        "create_workflow" or "remember_routine" => "Saving workflow",
        "list_workflows" => "Reading workflows",
        "run_workflow" => "Running workflow",
        "delete_workflow" => "Deleting workflow",
        "remember_app_alias" => "Remembering app mapping",
        "remember_path_alias" => "Remembering local path",
        "remember_link_alias" => "Remembering link",
        "remember_workflow_alias" => "Remembering workflow name",
        "list_learned_mappings" => "Reading learned mappings",
        "forget_learned_mapping" => "Forgetting learned mapping",
        "set_browser_preference" => "Saving browser preference",
        "request_sensitive_action" => "Asking for confirmation",
        "confirm_sensitive_action" => "Confirming action",
        "cancel_sensitive_action" => "Cancelling action",
        "open_gmail_draft" => "Preparing Gmail draft",
        "prepare_whatsapp_message" => "Preparing WhatsApp message",
        "copy_text" => "Copying text",
        "delegate_to_kiro" => "Handing the task to Kiro",
        "kiro_job_status" => "Checking Kiro",
        "kiro_job_control" => "Controlling Kiro job",
        "luma_focus" => "Checking focus",
        "remember_intent" or "recall_intent" or "list_intent_memory" or "forget_intent_memory" => "Using memory",
        _ => "Running safe action",
    };

    private void LogJarvisResult(string action, Dictionary<string, object> result)
    {
        if (_history == null)
            return;
        var success = result.TryGetValue("ok", out var ok) && ok is bool value && value;
        var message = result.TryGetValue("message", out var detail) ? detail?.ToString() : "";
        _history.Add(action, message, success, false);
    }
}
