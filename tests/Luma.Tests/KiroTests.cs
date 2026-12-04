using System.Text.Json;
using System.Windows.Threading;
using Luma.Core;
using Luma.Kiro;

namespace Luma.Tests;

public class KiroParsingTests
{
    [Fact]
    public void Reads_whoami_output()
    {
        Assert.Equal(KiroState.SignedOut, KiroDetector.ReadAccount(1, "{\"account\":null}").State);
        var (state, account) = KiroDetector.ReadAccount(0, "{\"account\":{\"email\":\"a@b.dev\"}}");
        Assert.Equal(KiroState.Ready, state);
        Assert.Equal("a@b.dev", account);
        Assert.Equal(KiroState.SignedOut, KiroDetector.ReadAccount(1, "Not logged in. Set the KIRO_API_KEY environment variable or run `kiro-cli login` first.").State);
    }

    [Fact]
    public void Parses_list_models_and_picks_the_cheapest_active_model_never_auto_or_experimental()
    {
        var models = KiroModels.ParseListModels("{\"models\":[{\"model_id\":\"auto\",\"model_name\":\"Auto\"},{\"model_id\":\"claude-sonnet-5.5\",\"model_name\":\"Claude Sonnet 5.5\"},{\"model_id\":\"claude-haiku-5.5\",\"model_name\":\"Claude Haiku 5.5\"},{\"model_id\":\"qwen3-coder-next\",\"model_name\":\"Qwen3 Coder Next\"}]}");
        Assert.Equal(4, models.Count);
        var cheapest = KiroModels.Cheapest(models);
        Assert.Equal("claude-haiku-5.5", cheapest.Id); // Qwen3 Coder Next (0.05x) is experimental, so it is skipped
        Assert.Equal(0.06, cheapest.Multiplier);
    }

    [Fact]
    public void Prefers_a_multiplier_the_cli_reports_and_does_not_guess_unknown_models()
    {
        var models = KiroModels.ParseListModels("[{\"id\":\"mystery-model\",\"name\":\"Mystery\"},{\"id\":\"house\",\"name\":\"House\",\"rate_multiplier\":0.5}]");
        Assert.Null(models.Single(m => m.Id == "mystery-model").Multiplier);
        Assert.Equal("house", KiroModels.Cheapest(models).Id);
    }

    [Fact]
    public void Reads_the_v3_session_model_option()
    {
        using var doc = JsonDocument.Parse("{\"sessionId\":\"s\",\"configOptions\":[{\"id\":\"model\",\"currentValue\":\"auto\",\"options\":[{\"value\":\"auto\",\"name\":\"Auto\"},{\"value\":\"claude-haiku-5.5\",\"name\":\"Claude Haiku 5.5\"}]}]}");
        var (models, current) = KiroModels.ParseConfigOptions(doc.RootElement);
        Assert.Equal("auto", current);
        Assert.Contains(models, m => m.Id == "claude-haiku-5.5");
    }
}

/// <summary>
/// ACP lifecycle against tests/FakeAcpAgent (a scripted stand-in for `kiro-cli acp`).
/// These are mocked integration tests: they prove Luma's protocol handling, not Kiro's service.
/// </summary>
public class KiroLifecycleTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("luma-kiro-tests-").FullName;
    private readonly Thread _uiThread;
    private readonly Dispatcher _ui;
    private readonly SettingsStore _store;
    private readonly KiroSupervisor _kiro;

    public KiroLifecycleTests()
    {
        LumaPaths.TestRoot = Path.Combine(_root, "appdata"); // never touch the real %LOCALAPPDATA%\Luma
        Dispatcher ui = null;
        using var ready = new ManualResetEventSlim();
        _uiThread = new Thread(() => { ui = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true };
        _uiThread.SetApartmentState(ApartmentState.STA);
        _uiThread.Start();
        ready.Wait();
        _ui = ui;
        _store = new SettingsStore(Path.Combine(_root, "settings.json"));
        _store.Load();
        _store.Update("kiro", s => { s.Kiro.ExecutableOverride = FakeAgent(); s.Kiro.WorkspaceRoot = Path.Combine(_root, "workspaces"); });
        _kiro = _ui.Invoke(() => new KiroSupervisor(_store, _ui));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("KIRO_FAKE_MODE", null);
        _kiro.StopAll();
        _ui.InvokeShutdown();
        LumaPaths.TestRoot = null;
        try { Directory.Delete(_root, true); } catch { }
    }

    private static string FakeAgent()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        var config = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "tests", "FakeAcpAgent"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var exe = Path.Combine(dir.FullName, "tests", "FakeAcpAgent", "bin", config, "net8.0", "FakeAcpAgent.exe");
        Assert.True(File.Exists(exe), "Build tests/FakeAcpAgent first: " + exe);
        return exe;
    }

    private async Task<KiroJob> RunToEnd(string mode, Func<KiroJob, Task> during = null, string expectFile = "index.html")
    {
        Environment.SetEnvironmentVariable("KIRO_FAKE_MODE", mode);
        var status = await _kiro.RefreshStatusAsync();
        Assert.Equal(KiroState.Ready, status.State);
        var (job, error) = _kiro.Start("Luma test: hi page", "Create a single index.html page displaying exactly: hi this is a test",
            expectFile: expectFile, expectText: expectFile == null ? null : "hi this is a test");
        Assert.True(job != null, error);
        if (during != null) await during(job);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (job.Active && DateTime.UtcNow < deadline) await Task.Delay(100);
        Assert.False(job.Active, "the job should have ended");
        return job;
    }

    [Fact]
    public async Task A_job_completes_only_after_luma_verifies_the_file()
    {
        var job = await RunToEnd("ok");
        Assert.Equal(KiroJobState.Completed, job.State);
        Assert.True(job.Verified, job.Note);
        Assert.Contains("hi this is a test", File.ReadAllText(Path.Combine(job.Workspace, "index.html")));
        Assert.StartsWith(Path.Combine(_root, "workspaces"), job.Workspace);
        Assert.Contains(job.Activity, a => a.Text.Contains("Writing index.html") && a.Status == "completed");
        Assert.Equal("Auto", job.Model);
    }

    [Fact]
    public async Task Done_without_the_file_is_not_reported_as_verified()
    {
        var job = await RunToEnd("nofile");
        Assert.Equal(KiroJobState.Completed, job.State);
        Assert.False(job.Verified);
        Assert.Contains("index.html", job.Note);
    }

    [Fact]
    public async Task Cancel_stops_that_job()
    {
        var job = await RunToEnd("slow", async j =>
        {
            var until = DateTime.UtcNow.AddSeconds(15);
            while (j.State != KiroJobState.Running && DateTime.UtcNow < until) await Task.Delay(50);
            Assert.True(await _kiro.CancelAsync(j.Id));
        });
        Assert.Equal(KiroJobState.Cancelled, job.State);
    }

    [Fact]
    public async Task Permission_requests_wait_for_the_users_choice()
    {
        var job = await RunToEnd("permission", async j =>
        {
            var until = DateTime.UtcNow.AddSeconds(15);
            while (j.Permission == null && DateTime.UtcNow < until) await Task.Delay(50);
            Assert.NotNull(j.Permission);
            Assert.Equal(KiroJobState.NeedsPermission, j.State);
            _kiro.Answer(j.Id, "allow");
        });
        Assert.Equal(KiroJobState.Completed, job.State);
        Assert.True(job.Verified);
    }

    [Fact]
    public async Task A_lost_connection_is_reported_as_interrupted()
    {
        var job = await RunToEnd("crash");
        Assert.Equal(KiroJobState.Interrupted, job.State);
        Assert.Contains("connection", job.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_missing_sign_in_fails_with_a_clear_message()
    {
        var job = await RunToEnd("auth");
        Assert.Equal(KiroJobState.Failed, job.State);
        Assert.Contains("sign in", job.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Signed_out_cli_is_detected_and_refused()
    {
        Environment.SetEnvironmentVariable("KIRO_FAKE_MODE", "signedout");
        var status = await _kiro.RefreshStatusAsync();
        Assert.Equal(KiroState.SignedOut, status.State);
        var (job, error) = _kiro.Start("x", "Create a single index.html page displaying exactly: hi");
        Assert.Null(job);
        Assert.Contains("signed in", error);
    }

    [Fact]
    public async Task Connection_test_reports_ready_and_the_accounts_models_without_a_prompt()
    {
        Environment.SetEnvironmentVariable("KIRO_FAKE_MODE", "ok");
        var result = await _kiro.TestConnectionAsync(CancellationToken.None);
        Assert.True(result.Ok, result.Message);
        Assert.Equal("auto", result.CurrentModel);
        Assert.Contains(result.Models, m => m.Id == "claude-haiku-5.5");
        Assert.Equal("claude-haiku-5.5", KiroModels.Cheapest(result.Models).Id);
    }

    [Fact]
    public async Task The_chosen_model_is_sent_on_session_new()
    {
        _store.Update("kiro", s => s.Kiro.ModelId = "claude-haiku-5.5");
        var job = await RunToEnd("ok");
        Assert.Equal("Claude Haiku 5.5", job.Model);
    }
}
