using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Luma.Core;

namespace Luma.Providers;

/// <summary>
/// OpenAI Responses API streaming adapter. Stateless (store=false): reasoning and
/// function-call items are replayed from ProviderRaw on the next request.
/// </summary>
public sealed class OpenAiChat
{
    private const string Base = "https://api.openai.com/v1/";

    public async Task<ChatResult> StreamAsync(string secret, ChatRequest request, Action<string> onText, CancellationToken token)
    {
        try
        {
            return await StreamOnceAsync(secret, request, onText, token, reasoningHints: true);
        }
        catch (ProviderException ex) when (ex.Failure == ProviderFailure.BadRequest && !ex.OutputStarted
            && (ex.Message.Contains("reasoning", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("include", StringComparison.OrdinalIgnoreCase)))
        {
            return await StreamOnceAsync(secret, request, onText, token, reasoningHints: false);
        }
    }

    private async Task<ChatResult> StreamOnceAsync(string secret, ChatRequest request, Action<string> onText, CancellationToken token, bool reasoningHints)
    {
        var body = BuildBody(request, reasoningHints);
        using var message = new HttpRequestMessage(HttpMethod.Post, Base + "responses") { Content = Http.Json(body.ToJsonString()) };
        message.Headers.Authorization = Http.Bearer(secret);
        var timing = new Http.Timing();
        using var response = await Http.SendAsync(ProviderId.OpenAI, message, token, stream: true);

        var text = new System.Text.StringBuilder();
        var calls = new List<ToolCall>();
        JsonArray output = null;
        var started = false;
        string finish = "";
        try
        {
            await foreach (var (evt, data) in Http.ReadSse(response, token))
            {
                if (data == "[DONE]") break;
                var node = JsonNode.Parse(data);
                var type = node?["type"]?.GetValue<string>() ?? evt ?? "";
                switch (type)
                {
                    case "response.output_text.delta":
                        var delta = node?["delta"]?.GetValue<string>();
                        if (!string.IsNullOrEmpty(delta))
                        {
                            timing.Mark();
                            started = true;
                            text.Append(delta);
                            onText?.Invoke(delta);
                        }
                        break;
                    case "response.completed":
                    case "response.incomplete":
                        output = node?["response"]?["output"] as JsonArray;
                        finish = type == "response.completed" ? "stop" : node?["response"]?["incomplete_details"]?["reason"]?.GetValue<string>() ?? "incomplete";
                        break;
                    case "response.failed":
                        var failure = node?["response"]?["error"]?["message"]?.GetValue<string>() ?? "The response failed.";
                        throw new ProviderException(ProviderFailure.Transient, "OpenAI: " + failure);
                    case "error":
                        var msg = node?["message"]?.GetValue<string>() ?? node?["error"]?["message"]?.GetValue<string>() ?? "stream error";
                        throw new ProviderException(ProviderFailure.Transient, "OpenAI: " + msg);
                }
            }
        }
        catch (ProviderException ex)
        {
            ex.OutputStarted = started;
            throw;
        }

        output ??= new JsonArray();
        foreach (var item in output)
        {
            if (item?["type"]?.GetValue<string>() != "function_call") continue;
            timing.Mark();
            calls.Add(new ToolCall
            {
                Id = item["call_id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N"),
                Name = item["name"]?.GetValue<string>() ?? "",
                ArgumentsJson = item["arguments"]?.GetValue<string>() ?? "{}",
            });
        }
        if (text.Length == 0)
        {
            // Some streams deliver text only in the final output.
            foreach (var item in output.Where(i => i?["type"]?.GetValue<string>() == "message"))
                foreach (var part in item["content"]?.AsArray() ?? new JsonArray())
                    if (part?["type"]?.GetValue<string>() == "output_text")
                    {
                        var t = part["text"]?.GetValue<string>() ?? "";
                        text.Append(t);
                        onText?.Invoke(t);
                    }
        }

        return new ChatResult
        {
            Text = text.ToString(),
            ToolCalls = calls,
            FinishReason = finish,
            ProviderRaw = SanitizeForReplay(output),
            FirstTokenLatency = timing.FirstToken ?? timing.Elapsed,
            Total = timing.Elapsed,
        };
    }

    // Output items are replayed as input; drop server-only fields that input rejects.
    private static JsonArray SanitizeForReplay(JsonArray output)
    {
        var replay = new JsonArray();
        foreach (var item in output)
        {
            if (item is not JsonObject obj) continue;
            var copy = (JsonObject)obj.DeepClone();
            copy.Remove("status");
            if (copy["type"]?.GetValue<string>() == "message")
                copy.Remove("id");
            replay.Add(copy);
        }
        return replay;
    }

    internal static JsonObject BuildBody(ChatRequest request, bool reasoningHints)
    {
        var input = new JsonArray();
        foreach (var m in request.Messages)
        {
            switch (m.Role)
            {
                case ChatRole.User:
                    var content = new JsonArray();
                    if (!string.IsNullOrEmpty(m.Text)) content.Add(new JsonObject { ["type"] = "input_text", ["text"] = m.Text });
                    if (m.Image?.Bytes is { Length: > 0 } bytes)
                        content.Add(new JsonObject { ["type"] = "input_image", ["image_url"] = $"data:{m.Image.MimeType};base64,{Convert.ToBase64String(bytes)}" });
                    input.Add(new JsonObject { ["role"] = "user", ["content"] = content });
                    break;
                case ChatRole.Assistant when m.RawProvider == ProviderId.OpenAI && m.ProviderRaw is JsonArray raw:
                    foreach (var item in raw) input.Add(item?.DeepClone());
                    break;
                case ChatRole.Assistant:
                    if (!string.IsNullOrEmpty(m.Text))
                        input.Add(new JsonObject { ["role"] = "assistant", ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = m.Text }) });
                    foreach (var call in m.ToolCalls)
                        input.Add(new JsonObject { ["type"] = "function_call", ["call_id"] = call.Id, ["name"] = call.Name, ["arguments"] = call.ArgumentsJson ?? "{}" });
                    break;
                case ChatRole.Tool:
                    input.Add(new JsonObject { ["type"] = "function_call_output", ["call_id"] = m.ToolCallId, ["output"] = m.ToolResultJson ?? "{}" });
                    break;
            }
        }

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["input"] = input,
            ["stream"] = true,
            ["store"] = false,
            ["max_output_tokens"] = request.MaxOutputTokens,
        };
        if (!string.IsNullOrWhiteSpace(request.System)) body["instructions"] = request.System;
        if (reasoningHints)
        {
            body["include"] = new JsonArray("reasoning.encrypted_content");
            body["reasoning"] = new JsonObject { ["effort"] = request.FastMode ? "low" : "medium" };
        }
        if (request.Tools.Count > 0)
        {
            var tools = new JsonArray();
            foreach (var tool in request.Tools)
                tools.Add(new JsonObject { ["type"] = "function", ["name"] = tool.Name, ["description"] = tool.Description, ["parameters"] = tool.Parameters.DeepClone() });
            body["tools"] = tools;
        }
        return body;
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(string secret, CancellationToken token)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, Base + "models");
        message.Headers.Authorization = Http.Bearer(secret);
        using var response = await Http.SendAsync(ProviderId.OpenAI, message, token, stream: false);
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
        return (root?["data"]?.AsArray() ?? new JsonArray()).Select(m => m?["id"]?.GetValue<string>()).Where(id => id != null).OrderBy(id => id).ToList();
    }

    /// <summary>Speech-to-text with gpt-transcribe (OpenAI's current recommended model).</summary>
    public async Task<string> TranscribeAsync(string secret, byte[] wav, CancellationToken token)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "speech.wav");
        form.Add(new StringContent("gpt-transcribe"), "model");
        using var message = new HttpRequestMessage(HttpMethod.Post, Base + "audio/transcriptions") { Content = form };
        message.Headers.Authorization = Http.Bearer(secret);
        using var response = await Http.SendAsync(ProviderId.OpenAI, message, token, stream: false);
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
        return root?["text"]?.GetValue<string>()?.Trim() ?? "";
    }
}
