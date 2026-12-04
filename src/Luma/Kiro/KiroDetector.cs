using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Luma.Core;

namespace Luma.Kiro;

public enum KiroState { Checking, Missing, SignedOut, Ready, Error }

public sealed record KiroStatus(KiroState State, string Path, string Version, string Account, string Detail)
{
    public string Text => State switch
    {
        KiroState.Checking => "Checking for the Kiro CLI…",
        KiroState.Missing => "The Kiro CLI isn't installed for this Windows user.",
        KiroState.SignedOut => $"Kiro CLI {Version} is installed but not signed in.",
        KiroState.Ready => $"Kiro CLI {Version} is ready" + (string.IsNullOrWhiteSpace(Account) ? "." : $" · {Account}"),
        _ => "Kiro CLI: " + Detail,
    };
}

/// <summary>Child processes get a scrubbed environment and explicit argument lists (no shell).</summary>
internal static class ChildProcess
{
    private static readonly string[] Keep =
    {
        "SystemRoot", "SystemDrive", "WINDIR", "COMSPEC", "PATH", "PATHEXT", "USERPROFILE", "APPDATA", "LOCALAPPDATA",
        "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "CommonProgramFiles", "TEMP", "TMP", "USERNAME",
        "USERDOMAIN", "HOMEDRIVE", "HOMEPATH", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "OS",
        "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "no_proxy",
    };

    public static ProcessStartInfo StartInfo(string exe, string cwd, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        info.Environment.Clear();
        foreach (var key in Keep)
            if (Environment.GetEnvironmentVariable(key) is { } value) info.Environment[key] = value;
        // The user's own Kiro configuration (e.g. KIRO_API_KEY for headless auth) passes through;
        // Luma's API keys, provider overrides and this process's session identifiers never do.
        foreach (System.Collections.DictionaryEntry pair in Environment.GetEnvironmentVariables())
        {
            var name = pair.Key?.ToString() ?? "";
            if (name.StartsWith("KIRO_", StringComparison.OrdinalIgnoreCase) && !name.Equals("KIRO_SESSION_ID", StringComparison.OrdinalIgnoreCase))
                info.Environment[name] = pair.Value?.ToString();
        }
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }

    public static async Task<(int Exit, string Out, string Err)> RunAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken token)
    {
        using var process = new Process { StartInfo = info };
        process.Start();
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("The Kiro CLI didn't answer in time.");
        }
        return (process.ExitCode, await stdout, await stderr);
    }
}

public static class KiroDetector
{
    public static string Find(string overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)) return overridePath;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>
        {
            Path.Combine(local, "Kiro-Cli", "kiro-cli.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Kiro-Cli", "kiro-cli.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "kiro-cli.exe"),
        };
        foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(Path.PathSeparator))
            {
                var d = dir.Trim().Trim('"');
                if (d.Length > 0 && Path.IsPathFullyQualified(d)) candidates.Add(Path.Combine(d, "kiro-cli.exe"));
            }
        return candidates.FirstOrDefault(File.Exists);
    }

    public static async Task<KiroStatus> DetectAsync(string overridePath, CancellationToken token)
    {
        var exe = Find(overridePath);
        if (exe == null) return new KiroStatus(KiroState.Missing, null, null, null, "");
        var temp = Directory.CreateTempSubdirectory("luma-kiro-probe-");
        try
        {
            var (code, output, _) = await ChildProcess.RunAsync(ChildProcess.StartInfo(exe, temp.FullName, new[] { "--version" }), TimeSpan.FromSeconds(15), token);
            var version = output.Trim().Replace("kiro-cli", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (code != 0 || version.Length is 0 or > 40) return new KiroStatus(KiroState.Error, exe, null, null, "kiro-cli --version failed.");
            var (whoCode, whoOut, whoErr) = await ChildProcess.RunAsync(ChildProcess.StartInfo(exe, temp.FullName, new[] { "whoami", "--format", "json" }), TimeSpan.FromSeconds(20), token);
            var (state, account) = ReadAccount(whoCode, whoOut + "\n" + whoErr);
            return new KiroStatus(state, exe, version, account, state == KiroState.Error ? "Couldn't confirm the Kiro login." : "");
        }
        catch (TimeoutException ex) { return new KiroStatus(KiroState.Error, exe, null, null, ex.Message); }
        catch (Exception ex) { return new KiroStatus(KiroState.Error, exe, null, null, ex.GetType().Name); }
        finally { try { temp.Delete(true); } catch { } }
    }

    internal static (KiroState State, string Account) ReadAccount(int exit, string output)
    {
        var text = (output ?? "").Trim();
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try
            {
                using var doc = JsonDocument.Parse(text[start..(end + 1)]);
                var root = doc.RootElement;
                if (root.TryGetProperty("account", out var account))
                {
                    if (account.ValueKind == JsonValueKind.Null) return (KiroState.SignedOut, null);
                    if (account.ValueKind == JsonValueKind.Object)
                    {
                        var email = account.TryGetProperty("email", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                        return (KiroState.Ready, email);
                    }
                    if (account.ValueKind == JsonValueKind.String) return (KiroState.Ready, account.GetString());
                }
            }
            catch (JsonException) { }
        }
        if (text.Contains("not logged in", StringComparison.OrdinalIgnoreCase) || text.Contains("login", StringComparison.OrdinalIgnoreCase) && exit != 0)
            return (KiroState.SignedOut, null);
        return exit == 0 ? (KiroState.Ready, null) : (KiroState.Error, null);
    }
}
