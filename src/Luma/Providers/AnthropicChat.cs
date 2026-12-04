using System.Text.Json.Nodes;
using Luma.Core;

namespace Luma.Providers;

/// <summary>Anthropic Messages API streaming adapter (API version 2026-10-21).</summary>
public sealed class AnthropicChat
{
    private const string Base = "https://api.anthropic.com/v1/";
    private const string Version = "2026-10-21";

    public async Task<ChatResult> StreamAsync(string secret, ChatRequest request, Action<string> onText, CancellationToken token)
    {
        try
        {
            return await StreamOnceAsync(secret, request, onText, token, effort: request.FastMode);
        }
        catch (ProviderException ex) when (ex.Failure == ProviderFailure.BadRequest && !ex.OutputStarted
            && ex.Message.Contains("effort", StringComparison.OrdinalIgnoreCase))
        {
            return await StreamOnceAsync(secret, request, onText, token, effort: false);
        }
    }

    private sealed class Block
    {
        public string Type;
        public string Id;
        public string Name;
        public System.Text.StringBuilder Text = new();
        public System.Text.StringBuilder Json = new();
        public System.Text.StringBuilder Signature = new();
        public string Data;
    }

    private async Task<ChatResult> StreamOnceAsync(string secret, ChatRequest request, Action<string> onText, CancellationToken token, bool effort)
    {
        var body = BuildBody(request, effort);
        using var message = new HttpRequestMessage(HttpMethod.Post, Base + "messages") { Content = Http.Json(body.ToJsonString()) };
        message.Headers.Add("x-api-key", secret);
        message.Headers.Add("anthropic-version", Version);
        var timing = new Http.Timing();
        using var response = await Http.SendAsync(ProviderId.Anthropic, message, token, stream: true);

        var blocks = new SortedDictionary<int, Block>();
        var text = new System.Text.StringBuilder();
        string stop = "";
        var started = false;
        try
        {
            await foreach (var (evt, data) in Http.ReadSse(response, token))
            {
                var node = JsonNode.Parse(data);
                var type = node?["type"]?.GetValue<string>() ?? evt;
                switch (type)
                {
                    case "content_block_start":
                    {
                        var index = node["index"]!.GetValue<int>();
                        var cb = node["content_block"];
                        var block = new Block
                        {
                            Type = cb?["type"]?.GetValue<string>(),
                            Id = cb?["id"]?.GetValue<string>(),
                            Name = cb?["name"]?.GetValue<string>(),
                            Data = cb?["data"]?.GetValue<string>(),
                        };
                        if (cb?["text"]?.GetValue<string>() is { Length: > 0 } initial) block.Text.Append(initial);
                        blocks[index] = block;
                        break;
                    }
                    case "content_block_delta":
                    {
                        var index = node["index"]!.GetValue<int>();
                        if (!blocks.TryGetValue(index, out var block)) break;
                        var delta = node["delta"];
                        switch (delta?["type"]?.GetValue<string>())
                        {
                            case "text_delta":
                                var t = delta["text"]?.GetValue<string>() ?? "";
                                block.Text.Append(t);
                                if (t.Length > 0)
                                {
                                    timing.Mark();
                                    started = true;
                                    text.Append(t);
                                    onText?.Invoke(t);
                                }
                                break;
                            case "input_json_delta":
                                block.Json.Append(delta["partial_json"]?.GetValue<string>() ?? "");
                                break;
                            case "thinking_delta":
                                block.Text.Append(delta["thinking"]?.GetValue<string>() ?? "");
                                break;
                            case "signature_delta":
                                block.Signature.Append(delta["signature"]?.GetValue<string>() ?? "");
                                break;
                        }
                        break;
                    }
                    case "message_delta":
                        stop = node?["delta"]?["stop_reason"]?.GetValue<string>() ?? stop;
                        break;
                    case "error":
                        var msg = node?["error"]?["message"]?.GetValue<string>() ?? "stream error";
                        var kind = node?["error"]?["type"]?.GetValue<string>() ?? "";
                        throw new ProviderException(kind == "overloaded_error" ? ProviderFailure.Transient : ProviderFailure.Transient, "Claude: " + msg);
                }
            }
        }
        catch (ProviderException ex)
        {
            ex.OutputStarted = started;
            throw;
        }

        var raw = new JsonArray();
        var calls = new List<ToolCall>();
        foreach (var block in blocks.Values)
        {
            switch (block.Type)
            {
                case "text":
                    raw.Add(new JsonObject { ["type"] = "text", ["text"] = block.Text.ToString() });
                    break;
                case "tool_use":
                    var json = block.Json.Length == 0 ? "{}" : block.Json.ToString();
                    JsonNode input;
                    try { input = JsonNode.Parse(json) ?? new JsonObject(); } catch { input = new JsonObject(); json = "{}"; }
                    raw.Add(new JsonObject { ["type"] = "tool_use", ["id"] = block.Id, ["name"] = block.Name, ["input"] = input });
                    calls.Add(new ToolCall { Id = block.Id, Name = block.Name, ArgumentsJson = json });
                    timing.Mark();
                    break;
                case "thinking":
                    raw.Add(new JsonObject { ["type"] = "thinking", ["thinking"] = block.Text.ToString(), ["signature"] = block.Signature.ToString() });
                    break;
                case "redacted_thinking":
                    raw.Add(new JsonObject { ["type"] = "redacted_thinking", ["data"] = block.Data });
                    break;
            }
        }

        return new ChatResult
        {
            Text = text.ToString(),
            ToolCalls = calls,
            FinishReason = stop,
            ProviderRaw = raw,
            FirstTokenLatency = timing.FirstToken ?? timing.Elapsed,
            Total = timing.Elapsed,
        };
    }

    internal static JsonObject BuildBody(ChatRequest request, bool effort)
    {
        var messages = new JsonArray();
        JsonArray pendingResults = null;
        void Flush()
        {
            if (pendingResults == null) return;
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = pendingResults });
            pendingResults = null;
        }

        foreach (var m in request.Messages)
        {
            if (m.Role == ChatRole.Tool)
            {
                pendingResults ??= new JsonArray();
                pendingResults.Add(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = m.ToolCallId, ["content"] = m.ToolResultJson ?? "{}" });
                continue;
            }
            Flush();
            if (m.Role == ChatRole.User)
            {
                var content = new JsonArray();
                if (m.Image?.Bytes is { Length: > 0 } bytes)
                    content.Add(new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = m.Image.MimeType, ["data"] = Convert.ToBase64String(bytes) },
                    });
                content.Add(new JsonObject { ["type"] = "text", ["text"] = string.IsNullOrEmpty(m.Text) ? "(no text)" : m.Text });
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = content });
            }
            else if (m.RawProvider == ProviderId.Anthropic && m.ProviderRaw is JsonArray raw && raw.Count > 0)
            {
                messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = raw.DeepClone() });
            }
            else
            {
                var content = new JsonArray();
                if (!string.IsNullOrEmpty(m.Text)) content.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
                foreach (var call in m.ToolCalls)
                    content.Add(new JsonObject { ["type"] = "tool_use", ["id"] = call.Id, ["name"] = call.Name, ["input"] = JsonNode.Parse(call.ArgumentsJson ?? "{}") });
                if (content.Count > 0) messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = content });
            }
        }
        Flush();

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = request.MaxOutputTokens,
            ["messages"] = messages,
            ["stream"] = true,
        };
        if (!string.IsNullOrWhiteSpace(request.System)) body["system"] = request.System;
        if (effort) body["output_config"] = new JsonObject { ["effort"] = "low" };
        if (request.Tools.Count > 0)
        {
            var tools = new JsonArray();
            foreach (var tool in request.Tools)
                tools.Add(new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["input_schema"] = tool.Parameters.DeepClone() });
            body["tools"] = tools;
        }
        return body;
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(string secret, CancellationToken token)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, Base + "models?limit=100");
        message.Headers.Add("x-api-key", secret);
        message.Headers.Add("anthropic-version", Version);
        using var response = await Http.SendAsync(ProviderId.Anthropic, message, token, stream: false);
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
        return (root?["data"]?.AsArray() ?? new JsonArray()).Select(m => m?["id"]?.GetValue<string>()).Where(id => id != null).ToList();
    }
}
