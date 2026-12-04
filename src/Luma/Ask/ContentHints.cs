using System.Text.RegularExpressions;

namespace Luma.Ask;

[Flags]
public enum ContentKind
{
    None = 0,
    Message = 1,
    Code = 2,
    Error = 4,
    Foreign = 8,
    Long = 16,
    Question = 32,
    Link = 64,
}

/// <summary>
/// Cheap local pre-check (ideas from Cursivis contentClassifier) that gives the model a hint.
/// It never decides on its own; the model makes the final choice.
/// </summary>
public static class ContentHints
{
    private static readonly Regex Greeting = new(@"^\s*(hi|hello|hey|dear|good (morning|afternoon|evening))\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex SignOff = new(@"\b(regards|best|thanks|thank you|cheers|sincerely)[,!.]?\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex Headers = new(@"^(from|to|subject|sent|date)\s*:", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex CodeSignals = new(@"(;\s*$|\{\s*$|^\s*\}|=>|\bfunction\b|\bdef\s+\w+\(|\bclass\s+\w+|\bpublic\s+|\bconst\s+\w+\s*=|\bimport\s+[\w{]|#include|\breturn\b.*;)", RegexOptions.Multiline);
    private static readonly Regex ErrorSignals = new(@"(Exception|Traceback \(most recent call last\)|\bError:|\berror\s+[A-Z]{2,}\d+|^\s+at\s+[\w.<>$]+\(|Segmentation fault|undefined is not|NullReference)", RegexOptions.Multiline);
    private static readonly Regex Url = new(@"^\s*https?://\S+\s*$", RegexOptions.IgnoreCase);

    public static ContentKind Classify(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ContentKind.None;
        var kind = ContentKind.None;
        var sample = text.Length > 8000 ? text[..8000] : text;
        if (Url.IsMatch(sample)) kind |= ContentKind.Link;
        if (Headers.Matches(sample).Count >= 2 || (Greeting.IsMatch(sample) && (SignOff.IsMatch(sample) || sample.Length < 2500))) kind |= ContentKind.Message;
        if (CodeSignals.Matches(sample).Count >= 2) kind |= ContentKind.Code;
        if (ErrorSignals.IsMatch(sample)) kind |= ContentKind.Error;
        var words = sample.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length;
        if (words > 250) kind |= ContentKind.Long;
        if (sample.TrimEnd().EndsWith('?') && words < 120) kind |= ContentKind.Question;
        if (LooksForeign(sample)) kind |= ContentKind.Foreign;
        return kind;
    }

    public static string Describe(AskContent content)
    {
        if (content == null) return "";
        if (content.IsImage) return content.Origin == "snip" ? "a snipped screen region (image)." : "an image.";
        var kind = Classify(content.Text);
        var parts = new List<string>();
        if (kind.HasFlag(ContentKind.Message)) parts.Add("looks like an email or chat message");
        if (kind.HasFlag(ContentKind.Error)) parts.Add("contains an error message or stack trace");
        else if (kind.HasFlag(ContentKind.Code)) parts.Add("looks like source code");
        if (kind.HasFlag(ContentKind.Foreign)) parts.Add("may not be in the reader's language");
        if (kind.HasFlag(ContentKind.Long)) parts.Add("is a long passage");
        if (kind.HasFlag(ContentKind.Question)) parts.Add("is a question");
        if (kind.HasFlag(ContentKind.Link)) parts.Add("is a single link");
        return parts.Count == 0 ? "" : "The selection " + string.Join(", ", parts) + ".";
    }

    /// <summary>True when most letters are outside the Latin script (e.g. Devanagari, CJK, Cyrillic, Arabic).</summary>
    private static bool LooksForeign(string text)
    {
        int letters = 0, nonLatin = 0;
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            letters++;
            if (c > 0x024F) nonLatin++;
        }
        return letters >= 12 && nonLatin > letters * 0.4;
    }
}
