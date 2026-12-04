namespace Luma.Focus;

public enum EnergyTrend { Draining, Restoring, Holding, Frozen, Paused }

public readonly record struct EnergyInputs(bool Distracted, bool Studying, bool MonitoringUnknown, bool Paused);

/// <summary>
/// The haunted-focus rules as a pure function. r = 100 / fullDrainSeconds.
///  - any configured distraction open: E -= r·dt (wins over Study; several distractions do not multiply)
///  - none open, required monitoring unknown: frozen (no invented detection, no recovery)
///  - none open + Study: E += r·dt (restoration takes exactly as long as the loss)
///  - none open, no Study: hold
///  - paused (locked, asleep, monitoring off): hold
/// </summary>
public static class EnergyModel
{
    public static EnergyTrend TrendFor(EnergyInputs i) =>
        i.Paused ? EnergyTrend.Paused
        : i.Distracted ? EnergyTrend.Draining
        : i.MonitoringUnknown ? EnergyTrend.Frozen
        : i.Studying ? EnergyTrend.Restoring
        : EnergyTrend.Holding;

    public static double Step(double energy, double dtSeconds, EnergyInputs inputs, double fullDrainSeconds)
    {
        energy = Clamp(energy);
        if (dtSeconds <= 0 || double.IsNaN(dtSeconds) || fullDrainSeconds <= 0) return energy;
        var rate = 100.0 / fullDrainSeconds;
        return TrendFor(inputs) switch
        {
            EnergyTrend.Draining => Clamp(energy - rate * dtSeconds),
            EnergyTrend.Restoring => Clamp(energy + rate * dtSeconds),
            _ => energy,
        };
    }

    /// <summary>Only distraction-free, unlocked, known-state Study time counts toward a session.</summary>
    public static bool QualifiesForStudy(EnergyInputs i) => i.Studying && !i.Distracted && !i.MonitoringUnknown && !i.Paused;

    public static double Clamp(double e) => double.IsNaN(e) ? 100 : Math.Clamp(e, 0, 100);

    public static string Mood(double energy) => energy switch
    {
        >= 85 => "Glowing",
        >= 60 => "Content",
        >= 35 => "A little dim",
        >= 10 => "Fading",
        > 0.5 => "Almost lifeless",
        _ => "Lifeless",
    };
}

/// <summary>Domain normalization and matching for distracting sites (no naive substring matching).</summary>
public static class DomainMatcher
{
    /// <summary>"https://www.Instagram.com/reels" → "instagram.com". Returns "" when invalid.</summary>
    public static string Normalize(string input)
    {
        input = (input ?? "").Trim().ToLowerInvariant();
        if (input.Length == 0 || input.Any(char.IsWhiteSpace)) return "";
        if (input.StartsWith("*.", StringComparison.Ordinal)) input = input[2..];
        if (!input.Contains("://", StringComparison.Ordinal)) input = "http://" + input;
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return "";
        string host;
        try { host = uri.IdnHost; } catch { host = uri.Host; }
        host = host.TrimEnd('.');
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        if (!host.Contains('.') && host != "localhost") return "";
        return host;
    }

    /// <summary>True when <paramref name="host"/> is the domain itself or one of its subdomains.</summary>
    public static bool Matches(string host, string domain)
    {
        host = Normalize(host);
        domain = Normalize(domain);
        if (host.Length == 0 || domain.Length == 0) return false;
        return host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
    }
}
