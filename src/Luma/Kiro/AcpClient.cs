using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Luma.Core;

namespace Luma.Kiro;

public sealed class AcpException : Exception
{
    public AcpException(int code, string message) : base(message) => Code = code;
    public int Code { get; }
}

/// <summary>
/// Agent Client Protocol client: newline-delimited JSON-RPC 2.0 over the stdio of
/// <c>kiro-cli acp --agent-engine=v3</c>. Responses settle requests; agent-to-client
/// requests (permissions) are answered or receive an explicit JSON-RPC error; notifications
/// are routed in arrival order. Killing stops only this child's own process tree.
/// </summary>
public sealed class AcpClient : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly Process _process;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly StringBuilder _stderr = new();
    private long _nextId;
    private int _disposed;

    private AcpClient(Process process)
    {
        _process = process;
        _process.EnableRaisingEvents = true;
        _process.Exited += (_, _) => FailAll("Kiro stopped unexpectedly.");
        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(ErrLoopAsync);
    }

    public event Action<string, JsonElement> Notification;
    public Func<string, JsonElement, Task<object>> Requests { get; set; }
    public bool HasExited { get { try { return _process.HasExited; } catch { return true; } } }
    public string StderrTail { get { lock (_stderr) return _stderr.ToString(); } }

    public static AcpClient Start(string exe, string cwd)
    {
        var info = ChildProcess.StartInfo(exe, cwd, new[] { "acp", "--agent-engine=v3" });
        var process = Process.Start(info) ?? throw new InvalidOperationException("Kiro CLI did not start.");
        return new AcpClient(process);
    }

    public async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken token, TimeSpan? timeout = null)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await WriteAsync(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, token);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (timeout is { } t) cts.CancelAfter(t);
            using (cts.Token.Register(() => tcs.TrySetCanceled()))
            {
                try { return await tcs.Task; }
                catch (TaskCanceledException) when (!token.IsCancellationRequested && timeout != null)
                {
                    throw new AcpException(-32098, $"Kiro didn't answer {method} in time.");
                }
            }
        }
        finally { _pending.TryRemove(id, out _); }
    }

    public Task NotifyAsync(string method, object parameters) =>
        WriteAsync(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters }, CancellationToken.None);

    private async Task WriteAsync(object message, CancellationToken token)
    {
        var line = JsonSerializer.Serialize(message, Json);
        await _write.WaitAsync(token);
        try
        {
            if (HasExited) throw new AcpException(-32099, "Kiro is not running.");
            await _process.StandardInput.WriteLineAsync(line);
            await _process.StandardInput.FlushAsync();
        }
        catch (IOException) { throw new AcpException(-32099, "Kiro closed its input."); }
        finally { _write.Release(); }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            string line;
            while ((line = await _process.StandardOutput.ReadLineAsync()) != null)
            {
                if (line.Length == 0 || line.Length > 16 * 1024 * 1024) continue;
                JsonElement root;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    root = doc.RootElement.Clone();
                }
                catch (JsonException) { continue; } // not protocol output
                Route(root);
            }
        }
        catch (Exception ex) { Log.Warn("ACP read loop ended: " + ex.GetType().Name); }
        FailAll("Kiro stopped unexpectedly.");
    }

    private async Task ErrLoopAsync()
    {
        try
        {
            string line;
            while ((line = await _process.StandardError.ReadLineAsync()) != null)
            {
                lock (_stderr)
                {
                    _stderr.AppendLine(line);
                    if (_stderr.Length > 6000) _stderr.Remove(0, _stderr.Length - 4000);
                }
            }
        }
        catch { }
    }

    private void Route(JsonElement root)
    {
        var hasId = root.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String;
        var hasMethod = root.TryGetProperty("method", out var methodElement) && methodElement.ValueKind == JsonValueKind.String;
        var parameters = root.TryGetProperty("params", out var p) ? p : default;
        if (hasMethod && hasId)
        {
            _ = AnswerAsync(id, methodElement.GetString(), parameters);
            return;
        }
        if (hasMethod)
        {
            try { Notification?.Invoke(methodElement.GetString(), parameters); }
            catch (Exception ex) { Log.Warn("ACP notification handler failed: " + ex.GetType().Name); }
            return;
        }
        if (hasId && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var key) && _pending.TryGetValue(key, out var tcs))
        {
            if (root.TryGetProperty("error", out var error))
            {
                var code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : -32603;
                var message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : "Kiro returned an error.";
                tcs.TrySetException(new AcpException(code, message));
            }
            else tcs.TrySetResult(root.TryGetProperty("result", out var result) ? result : default);
        }
    }

    private async Task AnswerAsync(JsonElement id, string method, JsonElement parameters)
    {
        try
        {
            if (Requests == null) throw new AcpException(-32601, "Method not found");
            var result = await Requests(method, parameters);
            await WriteAsync(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result ?? new object() }, CancellationToken.None);
        }
        catch (AcpException ex)
        {
            try { await WriteAsync(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new { code = ex.Code, message = ex.Message } }, CancellationToken.None); } catch { }
        }
        catch (Exception ex)
        {
            try { await WriteAsync(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new { code = -32603, message = ex.GetType().Name } }, CancellationToken.None); } catch { }
        }
    }

    private void FailAll(string message)
    {
        foreach (var pair in _pending)
            pair.Value.TrySetException(new AcpException(-32099, message));
    }

    /// <summary>Stops only this client's own process tree.</summary>
    public void Kill()
    {
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _process.StandardInput.Close(); } catch { }
        try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        Kill();
        _process.Dispose();
    }
}
