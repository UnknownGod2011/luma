using Luma.Core;

namespace Luma.Providers;

public enum KeyHealth { Unknown, Healthy, CoolingDown, Invalid, Disabled, Missing }

public sealed record KeyStatus(string Id, string Label, string Mask, KeyHealth Health, string Detail, DateTime? Until, bool Preferred);

/// <summary>
/// Per-provider key selection. Rules:
/// - the preferred key is used first; others only when it is invalid or cooling down;
/// - 401/403-key rejections disable that key (safe to fail over: nothing was dispatched);
/// - 429 cools the key AND, unless keys are declared separate projects, the whole pool, honoring
///   Retry-After, so rotation is never used to escape a shared quota;
/// - a live session keeps its key (lease affinity) until it ends.
/// </summary>
public sealed class KeyPool
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (KeyHealth Health, string Detail, DateTime? Until)> _state = new();
    private DateTime? _poolCooldownUntil;

    public KeyPool(ProviderId provider) => Provider = provider;

    public ProviderId Provider { get; }

    /// <summary>When false (default), a rate limit on one key pauses the whole pool.</summary>
    public bool KeysAreSeparateProjects { get; set; }

    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    public sealed record Lease(string KeyId, string Label);

    /// <summary>Chooses a usable key id from the configured order, or throws AllKeysUnavailable/NoKey.</summary>
    public Lease Acquire(IReadOnlyList<ProviderKeyInfo> keys, string preferredId, Func<string, bool> exists, ISet<string> exclude = null)
    {
        var now = Clock();
        lock (_gate)
        {
            var enabled = keys.Where(k => k.Enabled && exists(k.Id)).ToList();
            if (enabled.Count == 0)
                throw new ProviderException(ProviderFailure.NoKey, $"Add a {ProviderNames.Display(Provider)} API key in Models & Keys.");
            if (_poolCooldownUntil is { } poolUntil && poolUntil > now)
                throw new ProviderException(ProviderFailure.AllKeysUnavailable,
                    $"{ProviderNames.Display(Provider)} is rate limited. Try again in {Seconds(poolUntil - now)} s.", retryAfter: poolUntil - now);

            var ordered = enabled.OrderByDescending(k => k.Id == preferredId).ToList();
            foreach (var key in ordered)
            {
                if (exclude?.Contains(key.Id) == true) continue;
                var (health, _, until) = _state.TryGetValue(key.Id, out var s) ? s : (KeyHealth.Unknown, "", null);
                if (health == KeyHealth.Invalid) continue;
                if (health == KeyHealth.CoolingDown && until > now) continue;
                return new Lease(key.Id, key.Label);
            }

            var soonest = _state.Values.Where(v => v.Health == KeyHealth.CoolingDown && v.Until > now).Select(v => v.Until.Value).DefaultIfEmpty().Min();
            var invalid = ordered.Count(k => _state.TryGetValue(k.Id, out var s) && s.Health == KeyHealth.Invalid);
            var message = invalid == ordered.Count
                ? $"Every {ProviderNames.Display(Provider)} key was rejected. Check or replace them in Models & Keys."
                : soonest > now
                    ? $"All {ProviderNames.Display(Provider)} keys are cooling down. Try again in {Seconds(soonest - now)} s."
                    : $"No {ProviderNames.Display(Provider)} key is available right now.";
            throw new ProviderException(ProviderFailure.AllKeysUnavailable, message, retryAfter: soonest > now ? soonest - now : null);
        }
    }

    public void ReportSuccess(string keyId)
    {
        lock (_gate) _state[keyId] = (KeyHealth.Healthy, "Working", null);
    }

    public void ReportInvalid(string keyId, string detail)
    {
        lock (_gate) _state[keyId] = (KeyHealth.Invalid, detail, null);
    }

    public void ReportRateLimited(string keyId, TimeSpan? retryAfter)
    {
        var wait = retryAfter is { } r && r > TimeSpan.Zero ? (r > TimeSpan.FromMinutes(30) ? TimeSpan.FromMinutes(30) : r) : TimeSpan.FromSeconds(30);
        var until = Clock() + wait;
        lock (_gate)
        {
            _state[keyId] = (KeyHealth.CoolingDown, "Rate limited", until);
            if (!KeysAreSeparateProjects)
                _poolCooldownUntil = until;
        }
    }

    public void Forget(string keyId)
    {
        lock (_gate) _state.Remove(keyId);
    }

    public KeyStatus Status(ProviderKeyInfo key, bool preferred, bool exists)
    {
        if (!exists) return new(key.Id, key.Label, key.Mask, KeyHealth.Missing, "Secret missing; re-enter the key", null, preferred);
        if (!key.Enabled) return new(key.Id, key.Label, key.Mask, KeyHealth.Disabled, "Disabled", null, preferred);
        lock (_gate)
        {
            if (!_state.TryGetValue(key.Id, out var s)) return new(key.Id, key.Label, key.Mask, KeyHealth.Unknown, "Not tested yet", null, preferred);
            if (s.Health == KeyHealth.CoolingDown && s.Until <= Clock()) return new(key.Id, key.Label, key.Mask, KeyHealth.Healthy, "Ready", null, preferred);
            return new(key.Id, key.Label, key.Mask, s.Health, s.Detail, s.Until, preferred);
        }
    }

    private static int Seconds(TimeSpan span) => Math.Max(1, (int)Math.Ceiling(span.TotalSeconds));
}
