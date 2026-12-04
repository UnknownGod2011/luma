using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using KeyboardWtf.Services;
using Luma.Core;
using Luma.Home;
using Luma.Kiro;
using Luma.Pet;
using Luma.UI;
using Button = System.Windows.Controls.Button;

namespace Luma.App;

/// <summary>Kiro delegation wiring. The supervisor's lifetime is the app's, not a conversation's.</summary>
public sealed partial class LumaRuntime
{
    private KiroSupervisor _kiro;
    private TaskPanelWindow _taskPanel;

    private void StartKiro()
    {
        _kiro = new KiroSupervisor(Store, _ui);
        _kiro.Load();
        _kiro.Changed += RaiseStatus;
        _kiro.JobStarted += job => Dispatch(() => ShowTaskPanel(job.Id));
        _kiro.PermissionRequested += job =>
        {
            ShowTaskPanel(job.Id);
            Notice("Kiro", "Kiro is asking for your OK in the task panel (top right).", "info", 6000);
        };
        _kiro.JobFinished += job =>
        {
            ShowTaskPanel(job.Id, expand: false);
            switch (job.State)
            {
                case KiroJobState.Completed when job.Verified:
                    Pet?.Play(PetAction.Celebrate);
                    Notice("Kiro finished", $"“{job.Title}” is done. {job.Note}", "done", 6000);
                    break;
                case KiroJobState.Completed:
                    Notice("Kiro says it's done", job.Note ?? "Please check the result in the task panel.", "info", 6000);
                    break;
                case KiroJobState.Interrupted:
                    Notice("Kiro disconnected", job.Error ?? "The connection to Kiro was lost.", "error", 6000);
                    break;
                case KiroJobState.Failed:
                    Notice("Kiro stopped", job.Error ?? "The job failed.", "error", 6000);
                    break;
            }
        };
        _ = _kiro.RefreshStatusAsync(Lifetime);
    }

    private void StopKiro()
    {
        _kiro?.StopAll();
        _kiro?.Dispose();
    }

    public bool KiroJobsRunning => _kiro?.AnyRunning == true;

    public string KiroSummary
    {
        get
        {
            if (_kiro == null) return "Kiro: checking…";
            var running = _kiro.Jobs.FirstOrDefault(j => j.Active);
            if (running != null) return $"Running: {running.Title} · {running.CurrentStep}";
            var last = _kiro.Jobs.FirstOrDefault();
            var status = _kiro.Status.Text;
            return last == null ? status : $"{status}\nLast job: {last.Title} ({last.State.ToString().ToLowerInvariant()})";
        }
    }

    public void ShowTaskPanel(string jobId, bool expand = true)
    {
        _taskPanel ??= new TaskPanelWindow(_kiro);
        _taskPanel.ShowJob(jobId, expand);
    }

    private async Task<Dictionary<string, object>> KiroToolAsync(string name, JsonElement args, CancellationToken token)
    {
        switch (name)
        {
            case "delegate_to_kiro":
            {
                if (_kiro.Status.State is KiroState.Checking or KiroState.Error) await _kiro.RefreshStatusAsync(token);
                var title = JarvisToolRouter.GetString(args, "title");
                var brief = JarvisToolRouter.GetString(args, "brief");
                var (job, error) = await _ui.InvokeAsync(() => _kiro.Start(title, brief));
                if (job == null) return JarvisToolRouter.ToolResult(false, error);
                return new Dictionary<string, object>
                {
                    ["ok"] = true,
                    ["job_id"] = job.Id,
                    ["state"] = "starting",
                    ["workspace"] = job.Workspace,
                    ["message"] = $"Kiro accepted “{job.Title}” and is starting in {job.Workspace}. Progress shows in the top-right panel and continues if this conversation ends. It is not finished yet.",
                };
            }
            case "kiro_job_status":
            {
                var job = _kiro.Find(JarvisToolRouter.GetString(args, "job_id"));
                if (job == null) return JarvisToolRouter.ToolResult(false, "There are no Kiro jobs yet.");
                return new Dictionary<string, object>
                {
                    ["ok"] = true,
                    ["job_id"] = job.Id,
                    ["title"] = job.Title,
                    ["state"] = job.State.ToString().ToLowerInvariant(),
                    ["current_step"] = job.CurrentStep ?? "",
                    ["elapsed_seconds"] = (int)job.Elapsed.TotalSeconds,
                    ["workspace"] = job.Workspace,
                    ["summary"] = job.Active ? "" : job.Summary ?? "",
                    ["error"] = job.Error ?? "",
                    ["files"] = job.Outputs.ToArray(),
                    ["message"] = job.Active ? "The job is still running." : $"The job is {job.State.ToString().ToLowerInvariant()}.",
                };
            }
            case "kiro_job_control":
            {
                var job = _kiro.Jobs.FirstOrDefault(j => j.Active && (JarvisToolRouter.GetString(args, "job_id") is not { Length: > 0 } id || j.Id == id));
                if (job == null) return JarvisToolRouter.ToolResult(false, "No running Kiro job to cancel.");
                var ok = await _kiro.CancelAsync(job.Id);
                return JarvisToolRouter.ToolResult(ok, ok ? $"Cancelled “{job.Title}”. Its files so far stay in the workspace." : "That job couldn't be cancelled.");
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ guided Kiro setup

    private KiroSupervisor.ConnectionResult _kiroTest;
    private List<KiroModel> _kiroModels = new();
    private string _kiroSetupNote = "";
    private bool _kiroBusy;
    private Process _kiroLogin, _kiroInstaller;

    private async Task KiroTestAsync()
    {
        if (_kiroBusy) return;
        _kiroBusy = true;
        _kiroSetupNote = "Testing the connection… (no prompt is sent, so no credits are used)";
        RaiseStatus();
        try
        {
            _kiroTest = await _kiro.TestConnectionAsync(Lifetime);
            if (_kiroTest.Models.Count > 0) _kiroModels = _kiroTest.Models.ToList();
            _kiroSetupNote = "";
        }
        finally { _kiroBusy = false; RaiseStatus(); }
    }

    private void KiroSignIn()
    {
        if (_kiro.Status.Path == null) return;
        if (_kiroLogin is { HasExited: false }) { _kiroSetupNote = "The Kiro sign-in window is already open. Finish there, then come back."; RaiseStatus(); return; }
        try
        {
            // Kiro's own sign-in, in its own console window: Luma never sees the password or tokens.
            var info = ChildProcess.StartInfo(_kiro.Status.Path, Path.GetTempPath(), new[] { "login" });
            info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = false;
            info.CreateNoWindow = false;
            _kiroLogin = Process.Start(info);
            _kiroSetupNote = "Finish signing in to Kiro in the window that opened (it may open your browser). Luma checks again automatically.";
            _kiroTest = null;
            RaiseStatus();
            _ = WatchKiroLoginAsync(_kiroLogin);
        }
        catch (Exception ex)
        {
            _kiroSetupNote = "Luma couldn't open the Kiro sign-in: " + ex.Message;
            RaiseStatus();
        }
    }

    private async Task WatchKiroLoginAsync(Process login)
    {
        var deadline = DateTime.UtcNow.AddMinutes(10);
        while (DateTime.UtcNow < deadline && !Lifetime.IsCancellationRequested)
        {
            await Task.Delay(3000);
            var status = await _kiro.RefreshStatusAsync(Lifetime);
            if (status.State == KiroState.Ready) { _kiroSetupNote = "Signed in. Testing the connection…"; RaiseStatus(); await KiroTestAsync(); return; }
            if (login.HasExited) break;
        }
        await _kiro.RefreshStatusAsync(Lifetime);
        _kiroSetupNote = _kiro.Status.State == KiroState.Ready ? "" : "Sign-in didn't finish (the window was closed, or it was cancelled in the browser). Choose Sign in to try again.";
        RaiseStatus();
    }

    private void KiroInstall(Window owner)
    {
        var ok = System.Windows.MessageBox.Show(owner,
            "Luma will open PowerShell and run Kiro's official Windows installer:\n\nirm 'https://cli.kiro.dev/install.ps1' | iex\n\nYou'll see everything it does in that window. Continue?",
            "Install the Kiro CLI", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;
        try
        {
            var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = false };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-NoExit", "-Command", "irm 'https://cli.kiro.dev/install.ps1' | iex" }) info.ArgumentList.Add(a);
            _kiroInstaller = Process.Start(info);
            _kiroSetupNote = "The Kiro installer is running in PowerShell. Luma notices when it finishes.";
            RaiseStatus();
            _ = WatchKiroInstallAsync(_kiroInstaller);
        }
        catch (Exception ex) { _kiroSetupNote = "Couldn't start the installer: " + ex.Message; RaiseStatus(); }
    }

    private async Task WatchKiroInstallAsync(Process installer)
    {
        var deadline = DateTime.UtcNow.AddMinutes(15);
        while (DateTime.UtcNow < deadline && !Lifetime.IsCancellationRequested)
        {
            await Task.Delay(3000);
            if (KiroDetector.Find(Store.Current.Kiro.ExecutableOverride) != null)
            {
                await _kiro.RefreshStatusAsync(Lifetime);
                _kiroSetupNote = "Kiro CLI installed. Next: sign in.";
                RaiseStatus();
                return;
            }
            if (installer.HasExited) break;
        }
        await _kiro.RefreshStatusAsync(Lifetime);
        _kiroSetupNote = _kiro.Status.State == KiroState.Missing ? "Kiro CLI still isn't found. If the installer showed an error, use the download page instead." : "";
        RaiseStatus();
    }

    private void KiroUseCheapest()
    {
        var cheapest = KiroModels.Cheapest(_kiroModels);
        if (cheapest == null)
        {
            _kiroSetupNote = _kiroModels.Count == 0
                ? "Test the connection first so Luma can read the models your account has."
                : "Kiro didn't report credit costs for your models, so Luma won't guess. Pick one yourself or keep Kiro's default.";
            RaiseStatus();
            return;
        }
        Store.Update("kiro", s => { s.Kiro.ModelId = cheapest.Id; s.Kiro.ModelLabel = cheapest.Label; });
        _kiroSetupNote = $"Luma's Kiro jobs will use {cheapest.Label}.";
        RaiseStatus();
    }

    /// <summary>The tiny integration test from the Kiro page: one index.html, verified on disk.</summary>
    public (KiroJob Job, string Error) StartKiroSmokeTest() =>
        _kiro.Start("Luma test: hi page", "Create a single index.html page displaying exactly: hi this is a test",
            expectFile: "index.html", expectText: "hi this is a test");

    public (KiroJob Job, string Error) StartKiroTask(string text)
    {
        text = (text ?? "").Trim();
        var title = text.Length <= 60 ? text : text[..57].TrimEnd() + "…";
        return _kiro.Start(title, text);
    }

    public FrameworkElement BuildKiroPage(HomeWindow window,
        Func<string, string, UIElement[], ScrollViewer> page,
        Func<string, string, UIElement[], Border> section,
        Func<string, Action, Button> action)
    {
        var jobs = new StackPanel();
        var steps = new StackPanel();
        var note = Kit.Body("", Theme.Accent, 13);
        var modelPanel = new StackPanel();
        var taskBox = Kit.Input("Describe what Kiro should build…", "", 360);
        var taskNote = Kit.Caption("");

        UIElement Step(int number, string title, string state, string detail, params Button[] buttons)
        {
            var (glyph, brush) = state switch
            {
                "ok" => ("\uE73E", Theme.SuccessBrush),
                "wait" => ("\uE916", Theme.LavenderBrush),
                "todo" => ("\uE91F", Theme.Faint),
                _ => ("\uE7BA", Theme.DangerBrush),
            };
            var icon = new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = 15, Foreground = brush, Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Top };
            var body = Kit.VStack(4, Kit.Heading($"{number}. {title}", 14), Kit.Body(detail, Theme.Muted, 13));
            if (buttons.Length > 0) { var row = Kit.HStack(8, buttons); row.Margin = new Thickness(0, 6, 0, 0); body.Children.Add(row); }
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(icon);
            Grid.SetColumn(body, 1);
            grid.Children.Add(body);
            return grid;
        }

        void Render()
        {
            var s = _kiro.Status;
            steps.Children.Clear();
            var check = action("Check again", () => _ = _kiro.RefreshStatusAsync(Lifetime));
            if (s.State == KiroState.Checking)
                steps.Children.Add(Step(1, "Kiro CLI", "wait", "Checking whether the Kiro CLI is installed…"));
            else if (s.State == KiroState.Missing)
                steps.Children.Add(Step(1, "Install the Kiro CLI", "todo", "Kiro is optional. Install its command-line tool to let Luma hand off coding jobs.",
                    action("Install Kiro CLI…", () => KiroInstall(window)), action("Download page", () => Markdown.OpenUrl("https://kiro.dev/downloads/")), check));
            else
                steps.Children.Add(Step(1, "Kiro CLI", s.Path == null ? "error" : "ok", s.Path == null ? "Not found." : $"Installed{(s.Version == null ? "" : " · version " + s.Version)} · {s.Path}"));

            if (s.State is KiroState.Ready)
                steps.Children.Add(Step(2, "Kiro sign-in", "ok", $"Signed in to Kiro{(string.IsNullOrWhiteSpace(s.Account) ? "" : " as " + s.Account)}. This is Kiro's own account; Luma still has none."));
            else if (s.State is KiroState.SignedOut)
                steps.Children.Add(Step(2, "Sign in to Kiro", _kiroLogin is { HasExited: false } ? "wait" : "todo",
                    "Kiro needs its own sign-in (Builder ID, Google, GitHub or your company's Identity Center). It happens in Kiro's window and your browser; Luma never sees your password.",
                    action("Sign in to Kiro", KiroSignIn), action("Check again", () => _ = _kiro.RefreshStatusAsync(Lifetime))));
            else if (s.State is KiroState.Error)
                steps.Children.Add(Step(2, "Kiro sign-in", "error", "Couldn't confirm the Kiro sign-in: " + (string.IsNullOrWhiteSpace(s.Detail) ? "unknown error" : s.Detail),
                    action("Retry", () => _ = _kiro.RefreshStatusAsync(Lifetime)), action("Sign in to Kiro", KiroSignIn)));
            else
                steps.Children.Add(Step(2, "Kiro sign-in", "todo", "Install the CLI first."));

            var ready = s.State == KiroState.Ready;
            if (!ready)
                steps.Children.Add(Step(3, "Test the connection", "todo", "Available after you sign in."));
            else if (_kiroBusy)
                steps.Children.Add(Step(3, "Test the connection", "wait", "Testing… Luma starts Kiro, opens a session and closes it again without sending a prompt."));
            else if (_kiroTest == null)
                steps.Children.Add(Step(3, "Test the connection", "todo", "Checks that Kiro starts and opens a session. No prompt is sent, so it uses no credits.", action("Test connection", () => _ = KiroTestAsync())));
            else
                steps.Children.Add(Step(3, _kiroTest.Ok ? "Ready" : "Test the connection", _kiroTest.Ok ? "ok" : "error", _kiroTest.Message, action(_kiroTest.Ok ? "Test again" : "Retry", () => _ = KiroTestAsync())));

            note.Text = _kiroSetupNote;
            note.Visibility = string.IsNullOrWhiteSpace(_kiroSetupNote) ? Visibility.Collapsed : Visibility.Visible;

            modelPanel.Children.Clear();
            var options = new List<(string, string)> { ("", "Kiro's default (" + (_kiroTest?.CurrentModel ?? "auto") + ")") };
            options.AddRange(_kiroModels.Where(m => !m.IsAuto).OrderBy(m => m.Multiplier ?? 99).Select(m => (m.Id, m.Label)));
            var saved = Store.Current.Kiro.ModelId ?? "";
            if (saved.Length > 0 && options.All(o => o.Item1 != saved)) options.Add((saved, string.IsNullOrWhiteSpace(Store.Current.Kiro.ModelLabel) ? saved : Store.Current.Kiro.ModelLabel));
            var combo = Kit.Combo(options, saved, v => { Store.Update("kiro", x => { x.Kiro.ModelId = v; x.Kiro.ModelLabel = options.FirstOrDefault(o => o.Item1 == v).Item2 ?? ""; }); }, "Model for Luma's Kiro jobs", 360);
            modelPanel.Children.Add(combo);
            var cheap = action("Use the lowest-cost model", KiroUseCheapest);
            cheap.IsEnabled = ready;
            var row = Kit.HStack(8, cheap);
            row.Margin = new Thickness(0, 8, 0, 0);
            modelPanel.Children.Add(row);
            modelPanel.Children.Add(Kit.Caption(_kiroModels.Count == 0
                ? "Test the connection to load the models your Kiro account can use."
                : "Credit multipliers are Kiro's published rates (kiro.dev/docs/models). Experimental models are never picked automatically."));

            jobs.Children.Clear();
            foreach (var job in _kiro.Jobs.Take(12))
            {
                var open = Theme.RoundButton(Theme.Glyph(Theme.GlyphFolder, 11), "Open workspace folder", 28);
                open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { job.Workspace }, UseShellExecute = false }); } catch { } };
                var show = Theme.RoundButton(Theme.Glyph("\uE8A7", 11), "Show in the task panel", 28);
                show.Click += (_, _) => ShowTaskPanel(job.Id);
                var stateLabel = job.State == KiroJobState.Completed ? (job.Verified ? "Done" : "Check result") : job.State.ToString();
                var controls = Kit.HStack(6, Kit.Pill(stateLabel, job.State == KiroJobState.Completed && job.Verified ? Theme.SuccessBrush : job.Active ? Theme.Accent : Theme.Muted), show, open);
                if (job.Active)
                {
                    var cancel = Theme.RoundButton(Theme.Glyph(Theme.GlyphStop, 11), "Cancel job", 28);
                    cancel.Click += async (_, _) => await _kiro.CancelAsync(job.Id);
                    controls.Children.Add(cancel);
                }
                var line = Kit.Row(job.Title, $"{job.CreatedUtc.ToLocalTime():MMM d, HH:mm} · {(job.Active ? job.CurrentStep : job.Note ?? job.Error ?? job.CurrentStep)}", controls);
                line.Margin = new Thickness(0, 4, 0, 4);
                jobs.Children.Add(line);
            }
            if (jobs.Children.Count == 0) jobs.Children.Add(Kit.Caption("No jobs yet. Try the tiny test above, or say “Ask Kiro to build a one-page website for my bakery.”"));
        }
        Render();
        void OnChanged() => window.Dispatcher.BeginInvoke(Render);
        _kiro.Changed += OnChanged;
        StatusChanged += OnChanged;
        window.Unloaded += (_, _) => { _kiro.Changed -= OnChanged; StatusChanged -= OnChanged; };

        var smoke = action("Run the tiny test", () =>
        {
            var (job, error) = StartKiroSmokeTest();
            taskNote.Text = job == null ? error : $"Started in {job.Workspace}. Progress shows in the top-right panel.";
        });
        var start = action("Start task", () =>
        {
            if (string.IsNullOrWhiteSpace(taskBox.Text)) { taskNote.Text = "Describe the task first."; return; }
            var (job, error) = StartKiroTask(taskBox.Text);
            taskNote.Text = job == null ? error : $"Started in {job.Workspace}. It keeps running if you close this window.";
            if (job != null) taskBox.Text = "";
        });
        var root = Kit.Caption(_kiro.WorkspaceRoot);
        var change = action("Change…", () =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Folder for Kiro workspaces", InitialDirectory = _kiro.WorkspaceRoot };
            if (dialog.ShowDialog(window) == true)
            {
                Store.Update("kiro", s => s.Kiro.WorkspaceRoot = dialog.FolderName);
                root.Text = _kiro.WorkspaceRoot;
            }
        });
        var openRoot = action("Open", () =>
        {
            Directory.CreateDirectory(_kiro.WorkspaceRoot);
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { _kiro.WorkspaceRoot }, UseShellExecute = false });
        });
        var enabled = Kit.Switch(Store.Current.Kiro.Enabled, v => Store.Update("kiro", s => s.Kiro.Enabled = v), "Allow Kiro delegation");

        return page("Kiro", "Optional: hand bigger coding jobs to the Kiro CLI. Each job runs in its own folder; a panel at the top right shows its real progress, even after the conversation ends.", new UIElement[]
        {
            section("Set up Kiro", "Three short steps. Luma never changes your Kiro settings.", new UIElement[] { steps, note }),
            section("Model for Luma's jobs", "Smaller models cost fewer Kiro credits. Luma only lists models your account reports.", new UIElement[] { modelPanel }),
            section("Try it", "The tiny test asks for one index.html that shows “hi this is a test”, then Luma checks the file itself.", new UIElement[]
            {
                Kit.HStack(10, smoke),
                Kit.HStack(8, taskBox, start),
                taskNote,
                Kit.Row("Allow delegation", "When on, Jarvis can start a Kiro job after you ask for it.", enabled),
            }),
            section("Workspaces", "New jobs get a fresh folder here. Folders inside existing Git repositories or Luma's own install are refused.", new UIElement[]
            {
                root, Kit.HStack(10, change, openRoot),
            }),
            section("Jobs", "Closing a panel or ending a conversation never stops a job. Quitting Luma asks first. Interrupted jobs are never replayed automatically.", new UIElement[] { jobs }),
        });
    }
}