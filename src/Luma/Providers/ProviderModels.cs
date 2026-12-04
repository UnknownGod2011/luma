using System.Net;
using System.Text.Json.Nodes;
using Luma.Core;

namespace Luma.Providers;

[Flags]
public enum Capability
{
    None = 0,
    Text = 1,
    Vision = 2,
    ToolCalling = 4,
    LiveAudio = 8,
    Transcription = 16,
    SpeechOutput = 32,
}

public sealed record ToolSpec(string Name, string Description, JsonObject Parameters);

public sealed class ChatImage
{
    public byte[] Bytes { get; init; }
    public string MimeType { get; init; } = "image/png";
}

public enum ChatRole { User, Assistant, Tool }

public sealed class ToolCall
{
    public string Id { get; init; }
    public string Name { get; init; }
    public string ArgumentsJson { get; init; } = "{}";
}

public sealed class ChatMessage
{
    public ChatRole Role { get; init; }
    public string Text { get; init; } = "";
    public ChatImage Image { get; init; }
    public List<ToolCall> ToolCalls { get; init; } = new();
    /// <summary>For Role.Tool: the call this result answers.</summary>
    public string ToolCallId { get; init; }
    public string ToolName { get; init; }
    public string ToolResultJson { get; init; }
    /// <summary>Provider-native assistant content that must be replayed verbatim
    /// (Gemini thought signatures, Anthropic thinking blocks, OpenAI reasoning items).</summary>
    public JsonNode ProviderRaw { get; init; }
    public ProviderId? RawProvider { get; init; }

    public static ChatMessage User(string text, ChatImage image = null) => new() { Role = ChatRole.User, Text = text ?? "", Image = image };
}

public sealed class ChatRequest
{
    public string Model { get; init; }
    public string System { get; init; } = "";
    public List<ChatMessage> Messages { get; init; } = new();
    public List<ToolSpec> Tools { get; init; } = new();
    public int MaxOutputTokens { get; init; } = 2048;
    /// <summary>Low effort favors latency for interactive desktop use.</summary>
    public bool FastMode { get; init; } = true;
}

public sealed class ChatResult
{
    public string Text { get; init; } = "";
    public List<ToolCall> ToolCalls { get; init; } = new();
    public string FinishReason { get; init; } = "";
    public JsonNode ProviderRaw { get; init; }
    public TimeSpan FirstTokenLatency { get; init; }
    public TimeSpan Total { get; init; }
}

public enum ProviderFailure
{
    InvalidKey,
    RateLimited,
    ModelUnavailable,
    BadRequest,
    Transient,
    Network,
    AllKeysUnavailable,
    NoKey,
    Cancelled,
}

/// <summary>Failure with a user-safe message. Never contains key material.</summary>
public sealed class ProviderException : Exception
{
    public ProviderException(ProviderFailure failure, string message, HttpStatusCode? status = null, TimeSpan? retryAfter = null)
        : base(message)
    {
        Failure = failure;
        Status = status;
        RetryAfter = retryAfter;
    }

    public ProviderFailure Failure { get; }
    public HttpStatusCode? Status { get; }
    public TimeSpan? RetryAfter { get; }
    /// <summary>True once any streamed output reached the user; then a retry would duplicate text.</summary>
    public bool OutputStarted { get; set; }

    public static ProviderException FromStatus(ProviderId provider, HttpStatusCode status, string body, TimeSpan? retryAfter)
    {
        var name = ProviderNames.Display(provider);
        var detail = ProviderNames.SafeErrorDetail(body);
        return (int)status switch
        {
            401 => new(ProviderFailure.InvalidKey, $"{name} rejected this API key.", status),
            403 when detail.Contains("permission", StringComparison.OrdinalIgnoreCase) || detail.Contains("API key", StringComparison.OrdinalIgnoreCase)
                => new(ProviderFailure.InvalidKey, $"{name} denied this key: {detail}", status),
            403 => new(ProviderFailure.ModelUnavailable, $"{name} denied access to this model or feature. {detail}".Trim(), status),
            404 => new(ProviderFailure.ModelUnavailable, $"This {name} model is not available to your key. {detail}".Trim(), status),
            429 => new(ProviderFailure.RateLimited, $"{name} rate limit or quota reached." + (retryAfter is { } r ? $" Retry after {Math.Ceiling(r.TotalSeconds)} s." : ""), status, retryAfter),
            // Gemini answers a wrong or expired key with 400 INVALID_ARGUMENT / API_KEY_INVALID, not 401.
            400 when (body ?? "").Contains("API_KEY_INVALID", StringComparison.Ordinal) || detail.Contains("API key not valid", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("API key expired", StringComparison.OrdinalIgnoreCase)
                => new(ProviderFailure.InvalidKey, $"{name} rejected this API key. {detail}".Trim(), status),
            400 or 422 => new(ProviderFailure.BadRequest, $"{name} could not process the request. {detail}".Trim(), status),
            >= 500 => new(ProviderFailure.Transient, $"{name} had a temporary problem ({(int)status}).", status),
            _ => new(ProviderFailure.BadRequest, $"{name} returned {(int)status}. {detail}".Trim(), status),
        };
    }
}

public static class ProviderNames
{
    public static string Display(ProviderId id) => id switch
    {
        ProviderId.Gemini => "Gemini",
        ProviderId.OpenAI => "OpenAI",
        ProviderId.Anthropic => "Claude",
        _ => id.ToString(),
    };

    /// <summary>Extracts a short provider error message without echoing request content.</summary>
    public static string SafeErrorDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        try
        {
            var node = JsonNode.Parse(body);
            var message = node?["error"]?["message"]?.GetValue<string>()
                ?? node?["error"]?["type"]?.GetValue<string>()
                ?? node?["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(message))
                return Clip(message, 220);
        }
        catch { }
        return "";
    }

    private static string Clip(string value, int max)
    {
        var one = string.Join(' ', value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length <= max ? one : one[..max] + "…";
    }
}

public static class Capabilities
{
    public static Capability For(ProviderId provider, string model)
    {
        model = (model ?? "").ToLowerInvariant();
        return provider switch
        {
            ProviderId.Gemini when model.Contains("-live") => Capability.LiveAudio | Capability.ToolCalling | Capability.Text,
            ProviderId.Gemini when model.Contains("transcribe") => Capability.Transcription,
            ProviderId.Gemini when model.Contains("tts") => Capability.SpeechOutput,
            ProviderId.Gemini => Capability.Text | Capability.Vision | Capability.ToolCalling | Capability.Transcription,
            ProviderId.OpenAI when model.Contains("transcribe") => Capability.Transcription,
            ProviderId.OpenAI => Capability.Text | Capability.Vision | Capability.ToolCalling,
            ProviderId.Anthropic => Capability.Text | Capability.Vision | Capability.ToolCalling,
            _ => Capability.None,
        };
    }

    public static string Describe(Capability c)
    {
        var parts = new List<string>();
        if (c.HasFlag(Capability.Text)) parts.Add("text");
        if (c.HasFlag(Capability.Vision)) parts.Add("vision");
        if (c.HasFlag(Capability.ToolCalling)) parts.Add("tools");
        if (c.HasFlag(Capability.LiveAudio)) parts.Add("live voice");
        if (c.HasFlag(Capability.Transcription)) parts.Add("transcription");
        if (c.HasFlag(Capability.SpeechOutput)) parts.Add("speech");
        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }
}
