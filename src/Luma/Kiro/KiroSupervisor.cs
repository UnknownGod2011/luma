using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Luma.Core;
using Microsoft.Win32.SafeHandles;

namespace Luma.Kiro;

public enum KiroJobState { Starting, Running, NeedsPermission, Completed, Failed, Cancelled, Interrupted }

public sealed class KiroActivity
{
    public DateTime At { get; set; } = DateTime.UtcNow;
    public string Kind { get; set; } = "tool";
    public string Id { get; set; }
    public string Text { get; set; } = "";
    public string Status { get; set; } = "";
}

public sealed class KiroPermission
{
    public string Title { get; init; }
    public List<(string Id, string Name, string Kind)> Options { get; init; } = new();
    internal TaskCompletionSource<string> Choice { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed class KiroJob
{
    public string Id { get; set; }
    public string Title { get; set; }
    public string Brief { get; set; }
    public string Workspace { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public KiroJobState State { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
    public string SessionId { get; set; }
    public string StopReason { get; set; }
    public string Error { get; set; }
    public string CurrentStep { get; set; }
    public string Summary { get; set; }
    public List<string> Outputs { get; set; } = new();
    /// <summary>Model the session reported using (from its model configuration option).</summary>
    public string Model { get; set; }
    /// <summary>Optional check run after Kiro says it is done (e.g. the smoke test's index.html).</summary>
    public string ExpectFile { get; set; }
    public string ExpectText { get; set; }
    /// <summary>True only when Luma confirmed the result on disk.</summary>
    public bool Verified { get; set; }
    public string Note { get; set; }
    public List<KiroActivity> Activity { get; set; } = new();

    [JsonIgnore] public KiroPermission Permission { get; internal set; }
    [JsonIgnore] internal AcpClient Client { get; set; }
    [JsonIgnore] internal CancellationTokenSource Cts { get; } = new();
    [JsonIgnore] internal StringBuilder Message { get; } = new();
    [JsonIgnore] public bool Active => State is KiroJobState.Starting or KiroJobState.Running or KiroJobState.NeedsPermission;
    [JsonIgnore] public TimeSpan Elapsed => ((EndedUtc ?? DateTime.UtcNow) - (StartedUtc ?? CreatedUtc));
    [JsonIgnore] public string LiveMessage { get { lock (Message) return Message.ToString(); } }
}

/// <summary>
/// Supervises delegated Kiro jobs independently of voice, bubbles and windows. Each job has a
/// durable record and its own workspace folder; turns settle from the session/prompt response;
/// cancellation uses session/cancel and then stops only the job's own process tree. Jobs found
/// running after a restart are marked interrupted and are never replayed.
/// </summary>
public sealed class KiroSupervisor : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SettingsStore _store;
    private readonly Dispatcher _ui;
    private readonly List<KiroJob> _jobs = new();
    private readonly DispatcherTimer _notify;
    private bool _dirty;

    public KiroSupervisor(SettingsStore store, Dispatcher ui)
    {
        _store = store;
        _ui = ui;
        _notify = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(250) };
        _notify.Tick += (_, _) => { if (!_dirty) return; _dirty = false; Changed?.Invoke(); };
        _notify.Start();
    }

    public KiroStatus Status { get; private set; } = new(KiroState.Checking, null, null, null, "");
    public IReadOnlyList<KiroJob> Jobs { get { lock (_jobs) return _jobs.ToList(); } }
    public bool AnyRunning { get { lock (_jobs) return _jobs.Any(j => j.Active); } }
    public string WorkspaceRoot => string.IsNullOrWhiteSpace(_store.Current.Kiro.WorkspaceRoot) ? LumaPaths.DefaultWorkspaceRoot : _store.Current.Kiro.WorkspaceRoot;

    /// <summary>Raised on the UI thread (throttled) whenever status, jobs or activity change.</summary>
    public event Action Changed;
    public event Action<KiroJob> PermissionRequested;
    public event Action<KiroJob> JobStarted;
    public event Action<KiroJob> JobFinished;

    private void Touch() => _dirty = true;

    public void Load()
    {
        try
        {
            Directory.CreateDirectory(LumaPaths.Jobs);
            foreach (var file in Directory.EnumerateFiles(LumaPaths.Jobs, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(30))
            {
                try
                {
                    var job = JsonSerializer.Deserialize<KiroJob>(File.ReadAllText(file));
                    if (job == null) continue;
                    if (job.Active)
                    {
                        // Luma stopped while this job ran. Its files stay; it is never replayed.
                        job.State = KiroJobState.Interrupted;
                        job.Error = "Luma closed while this job was running. Files created so far are in the workspace. Start a new job to continue.";
                        job.EndedUtc ??= File.GetLastWriteTimeUtc(file);
                        Save(job);
                    }
                    lock (_jobs) _jobs.Add(job);
                }
                catch { }
            }
            lock (_jobs) _jobs.Sort((a, b) => b.CreatedUtc.CompareTo(a.CreatedUtc));
        }
        catch (Exception ex) { Log.Warn("Kiro job history unreadable: " + ex.GetType().Name); }
        Touch();
    }

    public async Task<KiroStatus> RefreshStatusAsync(CancellationToken token = default)
    {
        Status = Status with { State = KiroState.Checking };
        Touch();
        try { Status = await KiroDetector.DetectAsync(_store.Current.Kiro.ExecutableOverride, token); }
        catch (Exception ex) { Status = new KiroStatus(KiroState.Error, null, null, null, ex.GetType().Name); }
        Log.Info($"Kiro status: {Status.State} {Status.Version}");
        Touch();
        return Status;
    }

    /// <summary>Accepts a job and starts it in the background; returns at once.</summary>
    public (KiroJob Job, string Error) Start(string title, string brief, string modelId = null, string expectFile = null, string expectText = null)
    {
        title = Clean(title, 80);
        brief = (brief ?? "").Trim();
        if (title.Length == 0) title = "Kiro task";
        if (brief.Length < 8) return (null, "The task needs a fuller description.");
        if (brief.Length > 20_000) brief = brief[..20_000];
        if (!_store.Current.Kiro.Enabled) return (null, "Kiro delegation is turned off in Luma's Kiro settings.");
        if (Status.State == KiroState.Missing) return (null, "The Kiro CLI isn't installed. See Luma → Kiro for setup.");
        if (Status.State == KiroState.SignedOut) return (null, "Kiro isn't signed in. Open Luma → Kiro and choose Sign in.");
        if (Status.State != KiroState.Ready || Status.Path == null) return (null, "Kiro isn't ready: " + Status.Text);

        string workspace;
        try { workspace = CreateWorkspace(title, out _); }
        catch (Exception ex) { return (null, ex.Message); }

        var job = new KiroJob
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Title = title,
            Brief = brief,
            Workspace = workspace,
            State = KiroJobState.Starting,
            CreatedUtc = DateTime.UtcNow,
            CurrentStep = "Starting Kiro…",
            ExpectFile = expectFile,
            ExpectText = expectText,
        };
        var model = modelId ?? _store.Current.Kiro.ModelId;
        lock (_jobs) _jobs.Insert(0, job);
        Save(job);
        Touch();
        JobStarted?.Invoke(job);
        _ = Task.Run(() => RunAsync(job, Status.Path, string.IsNullOrWhiteSpace(model) ? null : model));
        return (job, null);
    }

    private string CreateWorkspace(string title, out string root)
    {
        root = WorkspaceRoot;
        Directory.CreateDirectory(root);
        var realRoot = RealPath(root);
        foreach (var blocked in ProtectedRoots())
        {
            if (Inside(realRoot, blocked) || Inside(blocked, realRoot))
                throw new InvalidOperationException("That workspace folder overlaps a protected folder. Choose another in Luma → Kiro.");
        }
        for (var dir = new DirectoryInfo(realRoot); dir != null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
                throw new InvalidOperationException("The workspace folder is inside an existing Git repository. Choose a separate folder in Luma → Kiro.");
        var slug = Regex.Replace(title.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 36) slug = slug[..36].Trim('-');
        var path = Path.Combine(root, $"{DateTime.Now:yyyyMMdd-HHmm}-{(slug.Length == 0 ? "task" : slug)}-{Guid.NewGuid().ToString("N")[..5]}");
        Directory.CreateDirectory(path);
        if (!Inside(RealPath(path), realRoot)) throw new InvalidOperationException("The workspace resolved outside the workspace root.");
        return path;
    }

    private IEnumerable<string> ProtectedRoots()
    {
        var list = new List<string>();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // Sources this project was built from are read-only by rule; never let a job write there.
        foreach (var candidate in new[]
                 {
                     Path.Combine(profile, "OneDrive", "Desktop", "keyboard.wtf"),
                     Path.Combine(profile, "Documents", "Codex", "keyboard-wtf-upgrade"),
                     Path.Combine(profile, ".codex"),
                     AppContext.BaseDirectory,
                     LumaPaths.AppData,
                     Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                 })
        {
            if (Directory.Exists(candidate)) { try { list.Add(RealPath(candidate)); } catch { } }
        }
        return list;
    }

    private static bool Inside(string path, string root)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        var r = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    private async Task RunAsync(KiroJob job, string exe, string modelId)
    {
        AcpClient client = null;
        try
        {
            job.StartedUtc = DateTime.UtcNow;
            Save(job);
            client = AcpClient.Start(exe, job.Workspace);
            job.Client = client;
            client.Notification += (method, p) => { if (method == "session/update") OnUpdate(job, p); };
            client.Requests = (method, p) => OnRequestAsync(job, method, p);
            AddActivity(job, "status", null, "Connecting to Kiro (ACP, CLI V3)", "in_progress");

            var init = await client.CallAsync("initialize", new
            {
                protocolVersion = 1,
                clientCapabilities = new { fs = new { readTextFile = false, writeTextFile = false }, terminal = false },
                clientInfo = new { name = "luma", title = "Luma", version = "1.0.0" },
            }, job.Cts.Token, TimeSpan.FromSeconds(60));
            if (init.ValueKind == JsonValueKind.Object && init.TryGetProperty("agentInfo", out var agent))
                Log.Info("Kiro ACP agent: " + agent.ToString());

            JsonElement session;
            try
            {
                object request = modelId == null
                    ? new { cwd = job.Workspace, mcpServers = Array.Empty<object>() }
                    : new { cwd = job.Workspace, mcpServers = Array.Empty<object>(), _meta = new { kiro = new { modelId } } };
                session = await client.CallAsync("session/new", request, job.Cts.Token, TimeSpan.FromSeconds(120));
            }
            catch (AcpException ex) when (ex.Code == -32000 || ex.Message.Contains("auth", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("login", StringComparison.OrdinalIgnoreCase))
            {
                job.State = KiroJobState.Failed;
                job.Error = "Kiro needs you to sign in. Open Luma → Kiro, choose Sign in, then ask again.";
                _ = RefreshStatusAsync();
                return;
            }
            job.SessionId = session.TryGetProperty("sessionId", out var sid) ? sid.GetString() : null;
            if (string.IsNullOrWhiteSpace(job.SessionId)) throw new AcpException(-32603, "Kiro didn't return a session.");
            var (models, current) = KiroModels.ParseConfigOptions(session);
            job.Model = models.FirstOrDefault(m => string.Equals(m.Id, current, StringComparison.OrdinalIgnoreCase))?.Name ?? current;
            if (job.Model != null) AddActivity(job, "status", "model", "Model: " + job.Model, "info");
            if (modelId != null && current != null && !string.Equals(current, modelId, StringComparison.OrdinalIgnoreCase))
                AddActivity(job, "status", "model-note", $"{modelId} isn't available to this account, so Kiro used {job.Model}", "info");
            job.State = KiroJobState.Running;
            job.CurrentStep = "Working…";
            UpdateActivity(job, null, "Connected to Kiro", "completed");
            Save(job);
            Touch();

            var prompt = client.CallAsync("session/prompt", new
            {
                sessionId = job.SessionId,
                prompt = new object[] { new { type = "text", text = BuildPrompt(job) } },
            }, CancellationToken.None);
            var cancelled = Task.Delay(Timeout.Infinite, job.Cts.Token);
            var first = await Task.WhenAny(prompt, cancelled);
            if (first != prompt)
            {
                job.CurrentStep = "Cancelling…";
                Touch();
                try { await client.NotifyAsync("session/cancel", new { sessionId = job.SessionId }); } catch { }
                await Task.WhenAny(prompt, Task.Delay(8000));
                job.State = KiroJobState.Cancelled;
                job.StopReason = "cancelled";
                return;
            }
            var result = await prompt;
            job.StopReason = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("stopReason", out var sr) && sr.ValueKind == JsonValueKind.String ? sr.GetString() : "end_turn";
            job.State = job.StopReason switch
            {
                "cancelled" => KiroJobState.Cancelled,
                "refusal" => KiroJobState.Failed,
                _ => KiroJobState.Completed,
            };
            if (job.StopReason == "refusal") job.Error = "Kiro declined this task.";
            else if (job.StopReason is "max_tokens" or "max_turn_requests") job.Error = $"Kiro stopped early ({job.StopReason}). The workspace may contain partial results.";
        }
        catch (OperationCanceledException) { job.State = KiroJobState.Cancelled; }
        catch (AcpException ex)
        {
            if (job.Cts.IsCancellationRequested) job.State = KiroJobState.Cancelled;
            else if (ex.Code == -32099 && job.SessionId != null)
            {
                // The agent process went away mid-task: not a failure of the task itself.
                job.State = KiroJobState.Interrupted;
                job.Error ??= "The connection to Kiro was lost before the job finished. Files created so far are in the workspace.";
            }
            else job.State = KiroJobState.Failed;
            job.Error ??= Friendly(ex.Message, client?.StderrTail);
        }
        catch (Exception ex)
        {
            job.State = KiroJobState.Failed;
            job.Error ??= "Kiro couldn't run: " + ex.Message;
        }
        finally
        {
            job.EndedUtc = DateTime.UtcNow;
            job.Permission?.Choice.TrySetResult(null);
            job.Permission = null;
            var message = job.LiveMessage.Trim();
            job.Summary = message.Length <= 2000 ? message : "…" + message[^2000..];
            job.Outputs = ListOutputs(job.Workspace);
            Verify(job);
            job.CurrentStep = job.State switch
            {
                KiroJobState.Completed => "Finished",
                KiroJobState.Cancelled => "Cancelled",
                _ => "Stopped",
            };
            if (client != null) await client.DisposeAsync();
            job.Client = null;
            Save(job);
            Touch();
            Log.Info($"Kiro job {job.Id} ended: {job.State} ({job.StopReason})");
            _ui.BeginInvoke(() => JobFinished?.Invoke(job));
        }
    }

    private static string BuildPrompt(KiroJob job) =>
        "You are working in a new, empty folder that Luma created for this task:\n" + job.Workspace + "\n" +
        "Create and edit files only inside this folder.\n\n" +
        "Task: " + job.Title + "\n" + job.Brief + "\n\n" +
        "When you are done, reply with a short summary of what you made and how to open or run it.";

    private void OnUpdate(KiroJob job, JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("update", out var update)) return;
        var kind = update.TryGetProperty("sessionUpdate", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : "";
        switch (kind)
        {
            case "agent_message_chunk":
                if (update.TryGetProperty("content", out var content) && content.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    lock (job.Message)
                    {
                        job.Message.Append(text.GetString());
                        if (job.Message.Length > 24_000) job.Message.Remove(0, job.Message.Length - 20_000);
                    }
                }
                break;
            case "tool_call":
            {
                var id = Str(update, "toolCallId");
                var title = Str(update, "title") ?? Str(update, "kind") ?? "Tool";
                var status = Str(update, "status") ?? "pending";
                AddActivity(job, "tool", id, title, status);
                job.CurrentStep = title;
                break;
            }
            case "tool_call_update":
            {
                var id = Str(update, "toolCallId");
                UpdateActivity(job, id, Str(update, "title"), Str(update, "status"));
                break;
            }
            case "plan":
                if (update.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
                {
                    var current = entries.EnumerateArray().FirstOrDefault(e => Str(e, "status") == "in_progress");
                    if (current.ValueKind == JsonValueKind.Object) job.CurrentStep = Str(current, "content") ?? job.CurrentStep;
                    var done = entries.EnumerateArray().Count(e => Str(e, "status") == "completed");
                    AddActivity(job, "plan", "plan", $"Plan: {done} of {entries.GetArrayLength()} steps done", "info", replace: true);
                }
                break;
            // agent_thought_chunk is private reasoning: deliberately not shown.
        }
        Touch();
    }

    private async Task<object> OnRequestAsync(KiroJob job, string method, JsonElement p)
    {
        if (method != "session/request_permission") throw new AcpException(-32601, "Method not found");
        var title = p.TryGetProperty("toolCall", out var call) ? Str(call, "title") ?? "a tool" : "a tool";
        var options = new List<(string, string, string)>();
        if (p.TryGetProperty("options", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var o in list.EnumerateArray())
                options.Add((Str(o, "optionId"), Str(o, "name") ?? Str(o, "optionId"), Str(o, "kind") ?? ""));
        // Render only the agent's own choices; one-time choices are preferred over persistent ones.
        var shown = options.Where(o => o.Item3 is "allow_once" or "reject_once").ToList();
        if (shown.Count == 0) shown = options;
        var permission = new KiroPermission { Title = title, Options = shown };
        job.Permission = permission;
        var previous = job.State;
        job.State = KiroJobState.NeedsPermission;
        AddActivity(job, "permission", null, "Asked permission: " + title, "waiting");
        Touch();
        _ui.BeginInvoke(() => PermissionRequested?.Invoke(job));
        string choice;
        using (job.Cts.Token.Register(() => permission.Choice.TrySetResult(null)))
            choice = await permission.Choice.Task;
        job.Permission = null;
        if (job.State == KiroJobState.NeedsPermission) job.State = previous == KiroJobState.NeedsPermission ? KiroJobState.Running : previous;
        var picked = shown.FirstOrDefault(o => o.Item1 == choice);
        AddActivity(job, "permission", null, choice == null ? "Permission request cancelled" : $"You chose: {picked.Item2}", choice == null ? "failed" : "completed");
        Touch();
        return choice == null
            ? new { outcome = new { outcome = "cancelled" } }
            : new { outcome = new { outcome = "selected", optionId = choice } };
    }

    /// <summary>"Done" is only claimed after Luma has looked at the workspace itself.</summary>
    private static void Verify(KiroJob job)
    {
        job.Verified = false;
        if (job.State != KiroJobState.Completed) return;
        if (!string.IsNullOrWhiteSpace(job.ExpectFile))
        {
            var path = Path.Combine(job.Workspace, job.ExpectFile);
            if (!File.Exists(path)) { job.Note = $"Kiro said it was done, but {job.ExpectFile} isn't in the workspace."; return; }
            var text = "";
            try { text = File.ReadAllText(path); } catch { }
            var visible = Regex.Replace(Regex.Replace(text, "<(script|style)[^>]*>[\\s\\S]*?</\\1>", " ", RegexOptions.IgnoreCase), "<[^>]+>", " ");
            visible = System.Net.WebUtility.HtmlDecode(Regex.Replace(visible, "\\s+", " ")).Trim();
            if (!string.IsNullOrWhiteSpace(job.ExpectText) && !visible.Contains(job.ExpectText, StringComparison.Ordinal))
            {
                job.Note = $"{job.ExpectFile} exists but doesn't show “{job.ExpectText}”.";
                return;
            }
            job.Verified = true;
            job.Note = $"Checked: {job.ExpectFile} shows “{job.ExpectText}”.";
            return;
        }
        if (job.Outputs.Count == 0) { job.Note = "Kiro said it was done, but the workspace has no files."; return; }
        job.Verified = true;
        job.Note = $"{job.Outputs.Count} item{(job.Outputs.Count == 1 ? "" : "s")} in the workspace.";
    }

    public sealed record ConnectionResult(bool Ok, string Message, IReadOnlyList<KiroModel> Models, string CurrentModel);

    /// <summary>
    /// Starts Kiro's ACP agent in a throwaway folder and creates a session without sending a
    /// prompt (no credits are used). Ready only when session/new succeeds.
    /// </summary>
    public async Task<ConnectionResult> TestConnectionAsync(CancellationToken token)
    {
        var status = await RefreshStatusAsync(token);
        if (status.State == KiroState.Missing) return new(false, "The Kiro CLI isn't installed yet.", Array.Empty<KiroModel>(), null);
        if (status.State == KiroState.SignedOut) return new(false, "Kiro isn't signed in yet. Choose Sign in, finish in your browser, then test again.", Array.Empty<KiroModel>(), null);
        if (status.State != KiroState.Ready || status.Path == null) return new(false, "Kiro couldn't be checked: " + status.Text, Array.Empty<KiroModel>(), null);
        var temp = Directory.CreateTempSubdirectory("luma-kiro-test-");
        AcpClient client = null;
        try
        {
            try { client = AcpClient.Start(status.Path, temp.FullName); }
            catch (Exception ex) { return new(false, "Luma couldn't start kiro-cli: " + ex.Message, Array.Empty<KiroModel>(), null); }
            client.Requests = (_, _) => Task.FromResult<object>(new { outcome = new { outcome = "cancelled" } });
            await client.CallAsync("initialize", new
            {
                protocolVersion = 1,
                clientCapabilities = new { fs = new { readTextFile = false, writeTextFile = false }, terminal = false },
                clientInfo = new { name = "luma", title = "Luma", version = "1.0.0" },
            }, token, TimeSpan.FromSeconds(45));
            var session = await client.CallAsync("session/new", new { cwd = temp.FullName, mcpServers = Array.Empty<object>() }, token, TimeSpan.FromSeconds(60));
            var (models, current) = KiroModels.ParseConfigOptions(session);
            if (models.Count == 0) models = await ListModelsAsync(token);
            var model = models.FirstOrDefault(m => string.Equals(m.Id, current, StringComparison.OrdinalIgnoreCase))?.Name ?? current;
            Log.Info($"Kiro connection test passed ({models.Count} models reported)");
            return new(true, model == null ? "Ready." : $"Ready. Kiro's default model here: {model}.", models, current);
        }
        catch (AcpException ex)
        {
            var message = ex.Code == -32000 || ex.Message.Contains("auth", StringComparison.OrdinalIgnoreCase)
                ? "Kiro says the sign-in is missing or expired. Choose Sign in, then test again."
                : Friendly(ex.Message, client?.StderrTail);
            Log.Warn("Kiro connection test failed: " + ex.Code);
            return new(false, message, Array.Empty<KiroModel>(), null);
        }
        catch (OperationCanceledException) { return new(false, "The test was cancelled.", Array.Empty<KiroModel>(), null); }
        finally
        {
            if (client != null) await client.DisposeAsync();
            try { temp.Delete(true); } catch { }
        }
    }

    /// <summary>Models the signed-in CLI reports (<c>kiro-cli chat --list-models --format json</c>).</summary>
    public async Task<List<KiroModel>> ListModelsAsync(CancellationToken token)
    {
        if (Status.Path == null) return new();
        var temp = Directory.CreateTempSubdirectory("luma-kiro-models-");
        try
        {
            var (code, output, _) = await ChildProcess.RunAsync(ChildProcess.StartInfo(Status.Path, temp.FullName, new[] { "chat", "--list-models", "--format", "json" }), TimeSpan.FromSeconds(30), token);
            return code == 0 ? KiroModels.ParseListModels(output) : new();
        }
        catch { return new(); }
        finally { try { temp.Delete(true); } catch { } }
    }

    public void Answer(string jobId, string optionId)
    {
        var job = Find(jobId);
        job?.Permission?.Choice.TrySetResult(optionId);
    }

    public async Task<bool> CancelAsync(string jobId)
    {
        var job = Find(jobId);
        if (job == null || !job.Active) return false;
        job.CurrentStep = "Cancelling…";
        Touch();
        job.Cts.Cancel();
        // RunAsync sends session/cancel and waits up to 8 s for Kiro to settle the turn.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (job.Active && DateTime.UtcNow < deadline) await Task.Delay(200);
        if (job.Active) job.Client?.Kill(); // last resort: only this job's own process tree
        return true;
    }

    public void StopAll()
    {
        foreach (var job in Jobs.Where(j => j.Active))
        {
            job.Cts.Cancel();
            try { job.Client?.NotifyAsync("session/cancel", new { sessionId = job.SessionId }).Wait(1500); } catch { }
            job.Client?.Kill();
            job.State = KiroJobState.Cancelled;
            job.Error = "Luma was closed.";
            job.EndedUtc = DateTime.UtcNow;
            Save(job);
        }
    }

    public KiroJob Find(string id)
    {
        lock (_jobs) return string.IsNullOrWhiteSpace(id) ? _jobs.FirstOrDefault() : _jobs.FirstOrDefault(j => j.Id == id);
    }

    public void Forget(string id)
    {
        lock (_jobs) _jobs.RemoveAll(j => j.Id == id && !j.Active);
        try { File.Delete(Path.Combine(LumaPaths.Jobs, id + ".json")); } catch { }
        Touch();
    }

    private void AddActivity(KiroJob job, string kind, string id, string text, string status, bool replace = false)
    {
        lock (job.Activity)
        {
            if (replace) job.Activity.RemoveAll(a => a.Kind == kind && a.Id == id);
            job.Activity.Add(new KiroActivity { Kind = kind, Id = id, Text = Clean(text, 160), Status = status ?? "" });
            if (job.Activity.Count > 200) job.Activity.RemoveRange(0, job.Activity.Count - 200);
        }
    }

    private void UpdateActivity(KiroJob job, string id, string title, string status)
    {
        lock (job.Activity)
        {
            var item = id == null ? job.Activity.LastOrDefault(a => a.Kind == "status") : job.Activity.LastOrDefault(a => a.Id == id);
            if (item == null) return;
            if (!string.IsNullOrWhiteSpace(title)) item.Text = Clean(title, 160);
            if (!string.IsNullOrWhiteSpace(status)) item.Status = status;
        }
    }

    private static List<string> ListOutputs(string workspace)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(workspace)
                .Select(Path.GetFileName)
                .Where(n => n is not (".git" or "node_modules" or ".kiro"))
                .OrderBy(n => n)
                .Take(14)
                .ToList();
        }
        catch { return new List<string>(); }
    }

    private void Save(KiroJob job)
    {
        try
        {
            Directory.CreateDirectory(LumaPaths.Jobs);
            string json;
            lock (job.Activity) json = JsonSerializer.Serialize(job, JsonOptions);
            var path = Path.Combine(LumaPaths.Jobs, job.Id + ".json");
            File.WriteAllText(path + ".tmp", json);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) { Log.Warn("Kiro job save failed: " + ex.GetType().Name); }
    }

    internal static string Friendly(string message, string stderr)
    {
        var tail = (stderr ?? "").Trim();
        var all = tail + " " + message;
        if (all.Contains("not logged in", StringComparison.OrdinalIgnoreCase) || all.Contains("login", StringComparison.OrdinalIgnoreCase) || all.Contains("expired", StringComparison.OrdinalIgnoreCase))
            return "Kiro needs you to sign in again. Open Luma → Kiro and choose Sign in.";
        if (all.Contains("model", StringComparison.OrdinalIgnoreCase) && (all.Contains("not available", StringComparison.OrdinalIgnoreCase) || all.Contains("unavailable", StringComparison.OrdinalIgnoreCase)))
            return "The chosen model isn't available to your Kiro account. Pick another model on Luma's Kiro page.";
        if (Regex.IsMatch(all, "network|connect|dns|unreachable|offline|timed out|timeout|ECONN", RegexOptions.IgnoreCase))
            return "Kiro couldn't reach its service. Check your internet connection, then try again.";
        if (all.Contains("in time", StringComparison.OrdinalIgnoreCase))
            return "Kiro didn't respond in time. Try again in a moment.";
        return string.IsNullOrWhiteSpace(message) ? "Kiro stopped unexpectedly." : message;
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Clean(string s, int max)
    {
        var one = string.Join(' ', (s ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length <= max ? one : one[..max] + "…";
    }

    // Final path with every junction/symlink resolved (GetFinalPathNameByHandle).
    internal static string RealPath(string path)
    {
        using var handle = CreateFile(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid) return Path.GetFullPath(path);
        var buffer = new StringBuilder(1024);
        var length = GetFinalPathNameByHandle(handle, buffer, buffer.Capacity, 0);
        if (length == 0 || length > buffer.Capacity) return Path.GetFullPath(path);
        var result = buffer.ToString();
        if (result.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + result[8..];
        if (result.StartsWith(@"\\?\", StringComparison.Ordinal)) return result[4..];
        return result;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, int length, int flags);

    public void Dispose() => _notify.Stop();
}
