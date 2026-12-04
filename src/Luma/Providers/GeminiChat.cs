using System.Text.Json;
using System.Text.Json.Nodes;
using Luma.Core;

namespace Luma.Providers;

/// <summary>Gemini generateContent streaming adapter (REST, x-goog-api-key header).</summary>
public sealed class GeminiChat
{
    private const string Base = "https://generativelanguage.googleapis.com/v1beta/";

    public async Task<ChatResult> StreamAsync(string secret, ChatRequest request, Action<string> onText, CancellationToken token)
    {
        try
        {
            return await StreamOnceAsync(secret, request, onText, token, thinkingHint: request.FastMode && SupportsThinkingLevel(request.Model));
        }
        catch (ProviderException ex) when (ex.Failure == ProviderFailure.BadRequest && !ex.OutputStarted
            && ex.Message.Contains("thinking", StringComparison.OrdinalIgnoreCase))
        {
            // Some models reject thinking controls; retry once without them (nothing was streamed).
            return await StreamOnceAsync(secret, request, onText, token, thinkingHint: false);
        }
    }

    private static bool SupportsThinkingLevel(string model) =>
        model != null && (model.StartsWith("gemini-3", StringComparison.Ordinal) || model.StartsWith("gemini-4", StringComparison.Ordinal));

    private async Task<ChatResult> StreamOnceAsync(string secret, ChatRequest request, Action<string> onText, CancellationToken token, bool thinkingHint)
    {
        var body = BuildBody(request, thinkingHint);
        using var message = new HttpRequestMessage(HttpMethod.Post,
            $"{Base}models/{Uri.EscapeDataString(request.Model)}:streamGenerateContent?alt=sse")
        {
            Content = Http.Json(body.ToJsonString()),
        };
        message.Headers.Add("x-goog-api-key", secret);
        var timing = new Http.Timing();
        using var response = await Http.SendAsync(ProviderId.Gemini, message, token, stream: true);

        var parts = new JsonArray();
        var text = new System.Text.StringBuilder();
        var calls = new List<ToolCall>();
        string finish = "";
        var started = false;
        try
        {
            await foreach (var (_, data) in Http.ReadSse(response, token))
            {
                var chunk = JsonNode.Parse(data);
                if (chunk?["error"] is JsonNode error)
                    throw new ProviderException(ProviderFailure.Transient, "Gemini: " + (error["message"]?.GetValue<string>() ?? "stream error"));
                var block = chunk?["promptFeedback"]?["blockReason"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(block))
                    throw new ProviderException(ProviderFailure.BadRequest, $"Gemini declined this request ({block}).");
                var candidate = chunk?["candidates"]?[0];
                if (candidate == null) continue;
                finish = candidate["finishReason"]?.GetValue<string>() ?? finish;
                if (candidate["content"]?["parts"] is not JsonArray chunkParts) continue;
                foreach (var part in chunkParts)
                {
                    if (part == null) continue;
                    parts.Add(part.DeepClone());
                    if (part["thought"]?.GetValue<bool>() == true) continue;
                    if (part["text"]?.GetValue<string>() is { Length: > 0 } t)
                    {
                        timing.Mark();
                        started = true;
                        text.Append(t);
                        onText?.Invoke(t);
                    }
                    else if (part["functionCall"] is JsonObject call)
                    {
                        timing.Mark();
                        calls.Add(new ToolCall
                        {
                            Id = call["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N"),
                            Name = call["name"]?.GetValue<string>() ?? "",
                            ArgumentsJson = call["args"]?.ToJsonString() ?? "{}",
                        });
                    }
                }
            }
        }
        catch (ProviderException ex)
        {
            ex.OutputStarted = started;
            throw;
        }

        if (finish is "SAFETY" or "RECITATION" or "PROHIBITED_CONTENT" or "BLOCKLIST" && text.Length == 0 && calls.Count == 0)
            throw new ProviderException(ProviderFailure.BadRequest, $"Gemini stopped without an answer ({finish}).");

        return new ChatResult
        {
            Text = text.ToString(),
            ToolCalls = calls,
            FinishReason = finish,
            ProviderRaw = new JsonObject { ["role"] = "model", ["parts"] = parts },
            FirstTokenLatency = timing.FirstToken ?? timing.Elapsed,
            Total = timing.Elapsed,
        };
    }

    internal static JsonObject BuildBody(ChatRequest request, bool thinkingHint)
    {
        var contents = new JsonArray();
        JsonArray pendingResponses = null;
        void Flush()
        {
            if (pendingResponses == null) return;
            contents.Add(new JsonObject { ["role"] = "user", ["parts"] = pendingResponses });
            pendingResponses = null;
        }

        foreach (var m in request.Messages)
        {
            if (m.Role == ChatRole.Tool)
            {
                pendingResponses ??= new JsonArray();
                JsonNode response;
                try { response = JsonNode.Parse(m.ToolResultJson ?? "{}"); }
                catch { response = new JsonObject { ["result"] = m.ToolResultJson }; }
                if (response is not JsonObject) response = new JsonObject { ["result"] = response };
                var fr = new JsonObject { ["name"] = m.ToolName, ["response"] = response };
                if (!string.IsNullOrEmpty(m.ToolCallId) && m.ToolCallId.Length < 80) fr["id"] = m.ToolCallId;
                pendingResponses.Add(new JsonObject { ["functionResponse"] = fr });
                continue;
            }
            Flush();
            if (m.Role == ChatRole.User)
            {
                var parts = new JsonArray();
                if (!string.IsNullOrEmpty(m.Text)) parts.Add(new JsonObject { ["text"] = m.Text });
                if (m.Image?.Bytes is { Length: > 0 } bytes)
                    parts.Add(new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = m.Image.MimeType, ["data"] = Convert.ToBase64String(bytes) } });
                contents.Add(new JsonObject { ["role"] = "user", ["parts"] = parts });
            }
            else if (m.RawProvider == ProviderId.Gemini && m.ProviderRaw != null)
            {
                contents.Add(m.ProviderRaw.DeepClone());
            }
            else
            {
                var parts = new JsonArray();
                if (!string.IsNullOrEmpty(m.Text)) parts.Add(new JsonObject { ["text"] = m.Text });
                foreach (var call in m.ToolCalls)
                    parts.Add(new JsonObject { ["functionCall"] = new JsonObject { ["name"] = call.Name, ["args"] = JsonNode.Parse(call.ArgumentsJson ?? "{}") } });
                contents.Add(new JsonObject { ["role"] = "model", ["parts"] = parts });
            }
        }
        Flush();

        var generation = new JsonObject { ["maxOutputTokens"] = request.MaxOutputTokens };
        if (thinkingHint) generation["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = "low" };
        var body = new JsonObject
        {
            ["contents"] = contents,
            ["generationConfig"] = generation,
        };
        if (!string.IsNullOrWhiteSpace(request.System))
            body["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = request.System }) };
        if (request.Tools.Count > 0)
        {
            var declarations = new JsonArray();
            foreach (var tool in request.Tools)
                declarations.Add(new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["parameters"] = tool.Parameters.DeepClone() });
            body["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = declarations });
        }
        return body;
    }

    public async Task<IReadOnlyList<(string Id, string[] Methods)>> ListModelsAsync(string secret, CancellationToken token)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, Base + "models?pageSize=500");
        message.Headers.Add("x-goog-api-key", secret);
        using var response = await Http.SendAsync(ProviderId.Gemini, message, token, stream: false);
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
        var list = new List<(string, string[])>();
        foreach (var model in root?["models"]?.AsArray() ?? new JsonArray())
        {
            var name = model?["name"]?.GetValue<string>() ?? "";
            if (name.StartsWith("models/", StringComparison.Ordinal)) name = name[7..];
            var methods = model?["supportedGenerationMethods"]?.AsArray().Select(m => m?.GetValue<string>() ?? "").ToArray() ?? Array.Empty<string>();
            list.Add((name, methods));
        }
        return list;
    }

    /// <summary>Transcribes WAV audio with a Gemini text model (audio input). Used for non-Live voice.</summary>
    public async Task<string> TranscribeAsync(string secret, byte[] wav, string model, CancellationToken token)
    {
        var request = new ChatRequest
        {
            Model = model,
            System = "Transcribe the user's speech exactly in its original language. Return only the transcript text, nothing else. If there is no speech, return an empty string.",
            Messages = { new ChatMessage { Role = ChatRole.User, Text = "Transcribe this recording.", Image = new ChatImage { Bytes = wav, MimeType = "audio/wav" } } },
            MaxOutputTokens = 1024,
        };
        var result = await StreamAsync(secret, request, null, token);
        return result.Text.Trim();
    }
}
