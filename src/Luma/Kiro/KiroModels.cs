using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Luma.Kiro;

/// <summary>A model the signed-in Kiro CLI reported. Luma never invents ids.</summary>
public sealed record KiroModel(string Id, string Name, double? Multiplier, bool Experimental, string Source)
{
    public bool IsAuto => Id.Equals("auto", StringComparison.OrdinalIgnoreCase) || Name.Equals("auto", StringComparison.OrdinalIgnoreCase);
    public string Label => Multiplier is { } m ? $"{Name} · {m.ToString("0.##", CultureInfo.InvariantCulture)}x credits{(Experimental ? " · experimental" : "")}" : Name;
}

/// <summary>
/// Reads the models a Kiro account can use, from `kiro-cli chat --list-models --format json` or
/// from the V3 session's "model" configuration option, and picks the lowest-cost suitable one.
/// Credit multipliers come from the CLI when it reports them; otherwise from Kiro's published
/// table (kiro.dev/docs/models/available-models, checked 4 Dec 2026), matched only against ids the
/// CLI actually returned.
/// </summary>
public static class KiroModels
{
    // Short-context credit multipliers and lifecycle from the Kiro docs. Keys match normalized ids/names.
    private static readonly (string Key, double Multiplier, bool Experimental)[] Documented =
    {
        ("qwen3-coder-next", 0.05, true),
        ("haiku-5.5", 0.06, false),
        ("minimax-m2.1", 0.15, true),
        ("gpt-6-luna", 0.2, true),
        ("deepseek-3.2", 0.25, true),
        ("minimax-m2.5", 0.25, false),
        ("glm-5", 0.5, false),
        ("gpt-5.6-luna", 0.6, false),
        ("ergo", 1.2, true),
        ("sonnet-5.5", 1.3, false),
        ("opus-5.5", 2.0, false),
        ("gpt-5.6-terra", 2.2, false),
        ("opus-5", 2.2, false),
        ("kimi-k3", 2.4, false),
        ("grok-4.7", 2.7, true),
        ("gpt-5.6-sol", 4.4, false),
        ("fable-5.2", 6.0, true),
        ("fable-5.1", 6.0, false),
        ("astra", 7.2, true),
    };

    private static readonly string[] IdKeys = { "model_id", "modelId", "id", "value" };
    private static readonly string[] NameKeys = { "model_name", "modelName", "display_name", "displayName", "name" };
    private static readonly string[] MultiplierKeys = { "rate_multiplier", "rateMultiplier", "credit_multiplier", "creditMultiplier", "cost_multiplier", "costMultiplier", "multiplier" };

    public static string Normalize(string s) =>
        Regex.Replace((s ?? "").ToLowerInvariant().Replace("claude", "").Replace("anthropic", ""), "[^a-z0-9.]+", "-").Trim('-');

    /// <summary>Parses the JSON printed by <c>kiro-cli chat --list-models --format json</c>.</summary>
    public static List<KiroModel> ParseListModels(string json)
    {
        var list = new List<KiroModel>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        var start = json.IndexOfAny(new[] { '{', '[' });
        if (start < 0) return list;
        try
        {
            using var doc = JsonDocument.Parse(json[start..]);
            Collect(doc.RootElement, list, "cli");
        }
        catch (JsonException) { }
        return Dedupe(list);
    }

    /// <summary>Parses the "model" option advertised by a V3 session/new response (ACP configOptions).</summary>
    public static (List<KiroModel> Models, string Current) ParseConfigOptions(JsonElement sessionResult)
    {
        var list = new List<KiroModel>();
        string current = null;
        if (sessionResult.ValueKind != JsonValueKind.Object) return (list, null);
        if (sessionResult.TryGetProperty("configOptions", out var options) && options.ValueKind == JsonValueKind.Array)
        {
            foreach (var option in options.EnumerateArray())
            {
                var id = Str(option, "id") ?? Str(option, "configId");
                if (!string.Equals(id, "model", StringComparison.OrdinalIgnoreCase)) continue;
                current = Str(option, "currentValue") ?? Str(option, "value");
                if (option.TryGetProperty("options", out var values)) CollectOptions(values, list);
            }
        }
        // Older unstable shape: { models: { availableModels: [...], currentModelId } }
        if (list.Count == 0 && sessionResult.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Object)
        {
            current ??= Str(models, "currentModelId");
            if (models.TryGetProperty("availableModels", out var available)) Collect(available, list, "session");
        }
        return (Dedupe(list), current);
    }

    /// <summary>Lowest known credit multiplier among Active (non-experimental) models; never "auto".</summary>
    public static KiroModel Cheapest(IEnumerable<KiroModel> models) =>
        models.Where(m => !m.IsAuto && m.Multiplier is > 0 && !m.Experimental)
              .OrderBy(m => m.Multiplier)
              .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
              .FirstOrDefault();

    private static void CollectOptions(JsonElement values, List<KiroModel> list)
    {
        if (values.ValueKind != JsonValueKind.Array) return;
        foreach (var v in values.EnumerateArray())
        {
            // Grouped options: { group, name, options: [...] }
            if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("options", out var nested) && nested.ValueKind == JsonValueKind.Array) { CollectOptions(nested, list); continue; }
            var model = FromObject(v, "session");
            if (model != null) list.Add(model);
        }
    }

    private static void Collect(JsonElement e, List<KiroModel> list, string source)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String) list.Add(Make(item.GetString(), item.GetString(), null, source));
                    else if (item.ValueKind == JsonValueKind.Object && FromObject(item, source) is { } m) list.Add(m);
                }
                break;
            case JsonValueKind.Object:
                foreach (var key in new[] { "models", "availableModels", "model_ids", "modelIds", "data" })
                    if (e.TryGetProperty(key, out var inner)) Collect(inner, list, source);
                break;
        }
    }

    private static KiroModel FromObject(JsonElement o, string source)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        var id = IdKeys.Select(k => Str(o, k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var name = NameKeys.Select(k => Str(o, k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? id;
        id ??= name;
        if (string.IsNullOrWhiteSpace(id)) return null;
        double? multiplier = null;
        foreach (var key in MultiplierKeys)
        {
            if (!o.TryGetProperty(key, out var m)) continue;
            if (m.ValueKind == JsonValueKind.Number && m.TryGetDouble(out var d)) { multiplier = d; break; }
            if (m.ValueKind == JsonValueKind.String && double.TryParse(m.GetString()?.TrimEnd('x', 'X'), NumberStyles.Float, CultureInfo.InvariantCulture, out var s)) { multiplier = s; break; }
        }
        if (multiplier == null && Str(o, "description") is { } description)
        {
            var match = Regex.Match(description, @"(\d+(?:\.\d+)?)\s*x", RegexOptions.IgnoreCase);
            if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) multiplier = parsed;
        }
        return Make(id, name, multiplier, source);
    }

    private static KiroModel Make(string id, string name, double? reported, string source)
    {
        var key = Normalize(id) + " " + Normalize(name);
        var documented = Documented.FirstOrDefault(d => key.Contains(d.Key, StringComparison.Ordinal));
        var known = documented.Key != null;
        var experimental = known && documented.Experimental;
        return new KiroModel(id.Trim(), (name ?? id).Trim(), reported ?? (known ? documented.Multiplier : null), experimental, source);
    }

    private static List<KiroModel> Dedupe(List<KiroModel> list) =>
        list.GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
