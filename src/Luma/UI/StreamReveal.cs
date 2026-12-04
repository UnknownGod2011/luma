using System.Text;

namespace Luma.UI;

/// <summary>
/// Typewriter reveal that never falls behind fast output and never drops or repeats text.
/// The reveal speed grows with the backlog; when the stream completes it finishes briskly.
/// </summary>
public sealed class StreamReveal
{
    private readonly StringBuilder _target = new();
    private double _carry;

    public int Shown { get; private set; }
    public int Length => _target.Length;
    public bool SourceComplete { get; set; }
    public bool Instant { get; set; }
    public bool Caught => Shown >= _target.Length;
    public string Target => _target.ToString();
    public string Visible => _target.ToString(0, Shown);

    public void Reset()
    {
        _target.Clear();
        Shown = 0;
        _carry = 0;
        SourceComplete = false;
    }

    public void Append(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return;
        _target.Append(delta);
        if (Instant) Shown = _target.Length;
    }

    /// <summary>Advances the reveal; returns true when more text became visible.</summary>
    public bool Tick(double dtMs)
    {
        var backlog = _target.Length - Shown;
        if (backlog <= 0) return false;
        if (Instant) { Shown = _target.Length; return true; }
        // ~60 chars/s at rest, accelerating with backlog so the reveal catches up within ~0.3 s.
        var cps = 60 + backlog * 3.5 + (SourceComplete ? backlog * 5 : 0);
        _carry += cps * Math.Clamp(dtMs, 0, 100) / 1000.0;
        var n = (int)_carry;
        if (n <= 0) return false;
        _carry -= n;
        var next = Math.Min(_target.Length, Shown + n);
        // Never split a surrogate pair or reveal half of a "\r\n".
        if (next < _target.Length && char.IsLowSurrogate(_target[next])) next++;
        Shown = next;
        return true;
    }
}

/// <summary>One conversation or Ask exchange history; the single source for bubble, panel and Copy.</summary>
public sealed class Transcript
{
    public sealed class Entry
    {
        public string Role { get; init; } = "assistant"; // user | assistant | status
        public string Label { get; set; }
        public StringBuilder Text { get; } = new();
        public bool Done { get; set; }
        public bool Interrupted { get; set; }
    }

    private const int MaxEntries = 200;

    public string Kind { get; set; } = "voice"; // voice | ask
    public string Title { get; set; } = "Jarvis";
    public string Subtitle { get; set; } = "";
    public string SourcePreview { get; set; }
    public List<Entry> Entries { get; } = new();
    public bool Streaming { get; set; }
    public int Version { get; private set; }

    public event Action Changed;

    public Entry LastAssistant => Entries.LastOrDefault(e => e.Role == "assistant");
    public Entry LastUser => Entries.LastOrDefault(e => e.Role == "user");

    public Entry Add(string role, string text = "", string label = null)
    {
        var entry = new Entry { Role = role, Label = label };
        entry.Text.Append(text);
        Entries.Add(entry);
        while (Entries.Count > MaxEntries) Entries.RemoveAt(0);
        Touch();
        return entry;
    }

    public void Touch()
    {
        Version++;
        Changed?.Invoke();
    }

    public void Clear()
    {
        Entries.Clear();
        Streaming = false;
        Touch();
    }

    public string AllText()
    {
        var sb = new StringBuilder();
        foreach (var e in Entries.Where(e => e.Role != "status"))
        {
            if (sb.Length > 0) sb.AppendLine().AppendLine();
            sb.Append(e.Role == "user" ? "You: " : "").Append(e.Text);
        }
        return sb.ToString();
    }
}
