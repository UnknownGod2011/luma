// Stand-in for `kiro-cli` in Luma's tests. It answers the same commands Luma uses
// (--version, whoami, chat --list-models, acp) and speaks newline-delimited JSON-RPC 2.0 on stdio
// like the Kiro CLI V3 ACP agent. Behaviour comes from KIRO_FAKE_MODE (KIRO_* variables are the
// only ones Luma passes through to Kiro): ok | slow | permission | crash | nofile | auth | signedout.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var mode = Environment.GetEnvironmentVariable("KIRO_FAKE_MODE") ?? "ok";
Console.OutputEncoding = new UTF8Encoding(false);
var first = args.FirstOrDefault() ?? "";

if (first == "--version") { Console.WriteLine("kiro-cli 9.9.9"); return 0; }
if (first == "whoami")
{
    if (mode == "signedout") { Console.WriteLine("{\"account\":null}"); return 1; }
    Console.WriteLine("{\"account\":{\"email\":\"tester@example.com\"}}");
    return 0;
}
if (first == "chat")
{
    Console.WriteLine("{\"models\":[{\"model_id\":\"auto\",\"model_name\":\"Auto\"},{\"model_id\":\"claude-sonnet-5.5\",\"model_name\":\"Claude Sonnet 5.5\"},{\"model_id\":\"claude-haiku-5.5\",\"model_name\":\"Claude Haiku 5.5\"},{\"model_id\":\"qwen3-coder-next\",\"model_name\":\"Qwen3 Coder Next\"}],\"default_model\":\"auto\"}");
    return 0;
}
if (first != "acp") return 2;

var output = Console.Out;
var writeLock = new object();
var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var pendingClientRequests = new Dictionary<string, TaskCompletionSource<JsonNode>>();
string cwd = Environment.CurrentDirectory;
string model = "auto";

void Send(JsonNode message)
{
    lock (writeLock)
    {
        output.WriteLine(message.ToJsonString());
        output.Flush();
    }
}

void Respond(JsonNode id, JsonNode result) => Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["result"] = result });
void Fail(JsonNode id, int code, string message) => Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } });
void Update(string sessionId, JsonObject update) => Send(new JsonObject
{
    ["jsonrpc"] = "2.0",
    ["method"] = "session/update",
    ["params"] = new JsonObject { ["sessionId"] = sessionId, ["update"] = update },
});

async Task<JsonNode> AskClient(string method, JsonObject parameters)
{
    var id = "agent-" + Guid.NewGuid().ToString("N")[..6];
    var tcs = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
    lock (pendingClientRequests) pendingClientRequests[id] = tcs;
    Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
    return await tcs.Task;
}

async Task RunPrompt(JsonNode id, string sessionId)
{
    Update(sessionId, new JsonObject { ["sessionUpdate"] = "plan", ["entries"] = new JsonArray(new JsonObject { ["content"] = "Write index.html", ["status"] = "in_progress" }) });
    Update(sessionId, new JsonObject { ["sessionUpdate"] = "tool_call", ["toolCallId"] = "t1", ["title"] = "Writing index.html", ["kind"] = "edit", ["status"] = "in_progress" });
    if (mode == "crash") { await Task.Delay(300); Environment.Exit(3); }
    if (mode == "slow")
    {
        await Task.WhenAny(cancelled.Task, Task.Delay(TimeSpan.FromMinutes(2)));
        Respond(id, new JsonObject { ["stopReason"] = "cancelled" });
        return;
    }
    if (mode == "permission")
    {
        var answer = await AskClient("session/request_permission", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["toolCall"] = new JsonObject { ["toolCallId"] = "t1", ["title"] = "Write index.html" },
            ["options"] = new JsonArray(
                new JsonObject { ["optionId"] = "allow", ["name"] = "Allow once", ["kind"] = "allow_once" },
                new JsonObject { ["optionId"] = "deny", ["name"] = "Reject", ["kind"] = "reject_once" }),
        });
        var picked = answer?["outcome"]?["optionId"]?.GetValue<string>();
        if (picked != "allow")
        {
            Update(sessionId, new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = "t1", ["status"] = "failed" });
            Respond(id, new JsonObject { ["stopReason"] = "end_turn" });
            return;
        }
    }
    if (mode != "nofile")
        File.WriteAllText(Path.Combine(cwd, "index.html"), "<!doctype html>\n<html><head><title>Test</title></head><body><p>hi this is a test</p></body></html>\n");
    Update(sessionId, new JsonObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = "t1", ["status"] = "completed" });
    Update(sessionId, new JsonObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JsonObject { ["type"] = "text", ["text"] = "Created index.html. Open it in a browser." } });
    Respond(id, new JsonObject { ["stopReason"] = "end_turn" });
}

string line;
while ((line = Console.In.ReadLine()) != null)
{
    JsonNode message;
    try { message = JsonNode.Parse(line); } catch { continue; }
    if (message is not JsonObject obj) continue;
    var id = obj["id"];
    var method = obj["method"]?.GetValue<string>();
    var parameters = obj["params"] as JsonObject;
    if (method == null && id != null)
    {
        // A response to one of our own requests (permission).
        TaskCompletionSource<JsonNode> tcs = null;
        lock (pendingClientRequests)
        {
            var key = id.ToString();
            if (pendingClientRequests.Remove(key, out var found)) tcs = found;
        }
        tcs?.TrySetResult(obj["result"]);
        continue;
    }
    switch (method)
    {
        case "initialize":
            Respond(id, new JsonObject { ["protocolVersion"] = 1, ["agentCapabilities"] = new JsonObject { ["loadSession"] = false }, ["authMethods"] = new JsonArray(), ["agentInfo"] = new JsonObject { ["name"] = "fake-kiro" } });
            break;
        case "session/new":
            if (mode == "auth") { Fail(id, -32000, "Authentication required"); break; }
            cwd = parameters?["cwd"]?.GetValue<string>() ?? cwd;
            model = parameters?["_meta"]?["kiro"]?["modelId"]?.GetValue<string>() ?? "auto";
            if (model is not ("auto" or "claude-haiku-5.5" or "claude-sonnet-5.5")) model = "auto"; // unknown ids keep the default
            Respond(id, new JsonObject
            {
                ["sessionId"] = "fake-session-1",
                ["configOptions"] = new JsonArray(new JsonObject
                {
                    ["id"] = "model",
                    ["name"] = "Model",
                    ["type"] = "select",
                    ["currentValue"] = model,
                    ["options"] = new JsonArray(
                        new JsonObject { ["value"] = "auto", ["name"] = "Auto" },
                        new JsonObject { ["value"] = "claude-sonnet-5.5", ["name"] = "Claude Sonnet 5.5" },
                        new JsonObject { ["value"] = "claude-haiku-5.5", ["name"] = "Claude Haiku 5.5" }),
                }),
            });
            break;
        case "session/prompt":
            var sessionId = parameters?["sessionId"]?.GetValue<string>() ?? "fake-session-1";
            _ = Task.Run(() => RunPrompt(id, sessionId));
            break;
        case "session/cancel":
            cancelled.TrySetResult();
            break;
        default:
            if (id != null) Fail(id, -32601, "Method not found");
            break;
    }
}
return 0;
