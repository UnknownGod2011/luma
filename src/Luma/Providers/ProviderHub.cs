using Luma.Core;

namespace Luma.Providers;

public sealed record ProviderReadiness(ProviderId Provider, int Keys, int Usable, string Model, string Summary);

public sealed record KeyTestResult(bool Ok, string Message, IReadOnlyList<string> Models, IReadOnlyList<string> LiveModels);

/// <summary>
/// Owns provider keys (vault + metadata), per-provider pools and the retry/failover policy.
/// Policy: failover to another key only for a definitive key rejection and only before any
/// output streamed; transient errors retry at most twice on the same key with backoff;
/// rate limits cool down (pool-wide unless keys are separate projects); no tool action is
/// ever repeated because tools run between inference calls, never inside a retried call.
/// </summary>
public sealed class ProviderHub
{
    private readonly SettingsStore _store;
    private readonly KeyVault _vault;
    private readonly Dictionary<ProviderId, KeyPool> _pools = Enum.GetValues<ProviderId>().ToDictionary(p => p, p => new KeyPool(p));
    private readonly GeminiChat _gemini = new();
    private readonly OpenAiChat _openai = new();
    private readonly AnthropicChat _anthropic = new();

    public ProviderHub(SettingsStore store, KeyVault vault)
    {
        _store = store;
        _vault = vault;
    }

    public event Action Changed;

    public GeminiChat Gemini => _gemini;
    public OpenAiChat OpenAI => _openai;

    public KeyPool Pool(ProviderId id) => _pools[id];

    public IReadOnlyList<KeyStatus> KeyStatuses(ProviderId id)
    {
        var settings = _store.Current.Provider(id);
        return settings.Keys.Select(k => _pools[id].Status(k, k.Id == settings.PreferredKeyId, _vault.Exists(id, k.Id))).ToList();
    }

    public bool HasUsableKey(ProviderId id) =>
        _store.Current.Provider(id).Keys.Any(k => k.Enabled && _vault.Exists(id, k.Id)
            && _pools[id].Status(k, false, true).Health is not (KeyHealth.Invalid or KeyHealth.Missing));

    public string AddKey(ProviderId id, string label, string secret)
    {
        secret = (secret ?? "").Trim();
        if (secret.Length < 12 || secret.Any(char.IsWhiteSpace))
            throw new ArgumentException("That does not look like an API key.");
        var info = new ProviderKeyInfo
        {
            Label = string.IsNullOrWhiteSpace(label) ? $"Key {DateTime.Now:MMM d HH:mm}" : label.Trim()[..Math.Min(40, label.Trim().Length)],
            Mask = KeyVault.Mask(secret),
        };
        _vault.Store(id, info.Id, secret);
        _store.Update("providers", s =>
        {
            var p = s.Provider(id);
            p.Keys.Add(info);
            p.PreferredKeyId ??= info.Id;
        });
        Changed?.Invoke();
        return info.Id;
    }

    public void RemoveKey(ProviderId id, string keyId)
    {
        _vault.Delete(id, keyId);
        _pools[id].Forget(keyId);
        _store.Update("providers", s =>
        {
            var p = s.Provider(id);
            p.Keys.RemoveAll(k => k.Id == keyId);
            if (p.PreferredKeyId == keyId) p.PreferredKeyId = p.Keys.FirstOrDefault()?.Id;
        });
        Changed?.Invoke();
    }

    public void SetEnabled(ProviderId id, string keyId, bool enabled)
    {
        _store.Update("providers", s => { var k = s.Provider(id).Keys.FirstOrDefault(x => x.Id == keyId); if (k != null) k.Enabled = enabled; });
        if (enabled) _pools[id].Forget(keyId);
        Changed?.Invoke();
    }

    public void SetPreferred(ProviderId id, string keyId)
    {
        _store.Update("providers", s => s.Provider(id).PreferredKeyId = keyId);
        Changed?.Invoke();
    }

    public void SetModel(ProviderId id, string model)
    {
        _store.Update("providers", s => s.Provider(id).TextModel = (model ?? "").Trim());
        Changed?.Invoke();
    }

    public string TextModel(ProviderId id) => _store.Current.Provider(id).TextModel;

    /// <summary>Quota scope is user-declared: same project (default, pool-wide cooldown) or separate projects.</summary>
    public void SyncScope(ProviderId id) => _pools[id].KeysAreSeparateProjects = _store.Current.Provider(id).SeparateProjects;

    public void SetSeparateProjects(ProviderId id, bool separate)
    {
        _store.Update("providers", s => s.Provider(id).SeparateProjects = separate);
        SyncScope(id);
        Changed?.Invoke();
    }

    /// <summary>Validates a key with a model listing (no generation cost) and reports Live models.</summary>
    public async Task<KeyTestResult> TestKeyAsync(ProviderId id, string keyId, CancellationToken token)
    {
        var secret = _vault.Read(id, keyId);
        if (secret == null) return new(false, "The stored key could not be read. Re-enter it.", Array.Empty<string>(), Array.Empty<string>());
        try
        {
            IReadOnlyList<string> models;
            IReadOnlyList<string> live = Array.Empty<string>();
            switch (id)
            {
                case ProviderId.Gemini:
                    var list = await _gemini.ListModelsAsync(secret, token);
                    models = list.Where(m => m.Methods.Contains("generateContent")).Select(m => m.Id).ToList();
                    live = list.Where(m => m.Methods.Any(x => x.Contains("bidiGenerateContent", StringComparison.OrdinalIgnoreCase)) || m.Id.Contains("-live")).Select(m => m.Id).ToList();
                    break;
                case ProviderId.OpenAI:
                    models = await _openai.ListModelsAsync(secret, token);
                    break;
                default:
                    models = await _anthropic.ListModelsAsync(secret, token);
                    break;
            }
            _pools[id].ReportSuccess(keyId);
            Changed?.Invoke();
            var message = $"Key works. {models.Count} models listed." + (id == ProviderId.Gemini
                ? (live.Count > 0 ? $" Live: {string.Join(", ", live.Take(4))}." : " No Live model listed for this key.")
                : "");
            return new(true, message + " A listing does not prove audio, vision or tool access.", models, live);
        }
        catch (ProviderException ex)
        {
            if (ex.Failure == ProviderFailure.InvalidKey) _pools[id].ReportInvalid(keyId, ex.Message);
            else if (ex.Failure == ProviderFailure.RateLimited) _pools[id].ReportRateLimited(keyId, ex.RetryAfter);
            Changed?.Invoke();
            return new(false, ex.Message, Array.Empty<string>(), Array.Empty<string>());
        }
    }

    public sealed record LiveLease(ProviderId Provider, string KeyId, string Secret);

    /// <summary>A key pinned for one live session (affinity). Report the outcome when it ends or fails.</summary>
    public LiveLease AcquireLive(ProviderId id, ISet<string> exclude = null)
    {
        var settings = _store.Current.Provider(id);
        SyncScope(id);
        var lease = _pools[id].Acquire(settings.Keys, settings.PreferredKeyId, k => _vault.Exists(id, k), exclude);
        var secret = _vault.Read(id, lease.KeyId) ?? throw new ProviderException(ProviderFailure.NoKey, "The stored key could not be read. Re-enter it in Models & Keys.");
        return new LiveLease(id, lease.KeyId, secret);
    }

    public void ReportLiveFailure(LiveLease lease, int? status)
    {
        if (lease == null) return;
        if (status is 401 or 403) _pools[lease.Provider].ReportInvalid(lease.KeyId, "Rejected for Live");
        else if (status == 429) _pools[lease.Provider].ReportRateLimited(lease.KeyId, null);
        Changed?.Invoke();
    }

    public void ReportLiveSuccess(LiveLease lease)
    {
        if (lease == null) return;
        _pools[lease.Provider].ReportSuccess(lease.KeyId);
        Changed?.Invoke();
    }

    /// <summary>Runs one streamed inference call with the key policy described on the class.</summary>
    public async Task<ChatResult> ChatAsync(ProviderId id, ChatRequest request, Action<string> onText, CancellationToken token)
    {
        var settings = _store.Current.Provider(id);
        SyncScope(id);
        var excluded = new HashSet<string>();
        var transientAttempts = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var lease = _pools[id].Acquire(settings.Keys, settings.PreferredKeyId, k => _vault.Exists(id, k), excluded);
            var secret = _vault.Read(id, lease.KeyId);
            if (secret == null) { excluded.Add(lease.KeyId); continue; }
            try
            {
                var result = id switch
                {
                    ProviderId.Gemini => await _gemini.StreamAsync(secret, request, onText, token),
                    ProviderId.OpenAI => await _openai.StreamAsync(secret, request, onText, token),
                    _ => await _anthropic.StreamAsync(secret, request, onText, token),
                };
                _pools[id].ReportSuccess(lease.KeyId);
                return result;
            }
            catch (ProviderException ex) when (!ex.OutputStarted && ex.Failure == ProviderFailure.InvalidKey)
            {
                _pools[id].ReportInvalid(lease.KeyId, ex.Message);
                excluded.Add(lease.KeyId);
                Changed?.Invoke();
                Log.Warn($"{id} key '{lease.Label}' was rejected; trying another configured key if any.");
            }
            catch (ProviderException ex) when (ex.Failure == ProviderFailure.RateLimited)
            {
                _pools[id].ReportRateLimited(lease.KeyId, ex.RetryAfter);
                Changed?.Invoke();
                if (ex.OutputStarted || !_pools[id].KeysAreSeparateProjects) throw;
                excluded.Add(lease.KeyId);
            }
            catch (ProviderException ex) when (!ex.OutputStarted && ex.Failure is ProviderFailure.Transient or ProviderFailure.Network && transientAttempts < 2)
            {
                transientAttempts++;
                await Task.Delay(TimeSpan.FromMilliseconds(400 * Math.Pow(2, transientAttempts)), token);
            }
        }
    }

    public ProviderReadiness Readiness(ProviderId id)
    {
        var statuses = KeyStatuses(id);
        var usable = statuses.Count(s => s.Health is KeyHealth.Healthy or KeyHealth.Unknown);
        var model = TextModel(id);
        var summary = statuses.Count == 0 ? "No key"
            : usable == 0 ? (statuses.Any(s => s.Health == KeyHealth.CoolingDown) ? "Cooling down" : "Keys need attention")
            : statuses.Any(s => s.Health == KeyHealth.Healthy) ? "Ready" : "Added, not tested";
        return new(id, statuses.Count, usable, model, summary);
    }

    public Task<string> TranscribeAsync(byte[] wav, CancellationToken token)
    {
        var preferOpenAi = string.Equals(_store.Current.Voice.SpeechInput, "openai", StringComparison.OrdinalIgnoreCase);
        if ((preferOpenAi || !HasUsableKey(ProviderId.Gemini)) && HasUsableKey(ProviderId.OpenAI))
            return WithKey(ProviderId.OpenAI, secret => _openai.TranscribeAsync(secret, wav, token));
        if (HasUsableKey(ProviderId.Gemini))
            return WithKey(ProviderId.Gemini, secret => _gemini.TranscribeAsync(secret, wav, "gemini-3.5-flash-lite", token));
        throw new ProviderException(ProviderFailure.NoKey,
            "Voice input for this provider needs a speech-to-text key: add an OpenAI key (gpt-transcribe) or a Gemini key. You can always type instead.");
    }

    private async Task<string> WithKey(ProviderId id, Func<string, Task<string>> run)
    {
        var settings = _store.Current.Provider(id);
        var lease = _pools[id].Acquire(settings.Keys, settings.PreferredKeyId, k => _vault.Exists(id, k));
        var secret = _vault.Read(id, lease.KeyId) ?? throw new ProviderException(ProviderFailure.NoKey, "Stored key unreadable.");
        try
        {
            var result = await run(secret);
            _pools[id].ReportSuccess(lease.KeyId);
            return result;
        }
        catch (ProviderException ex)
        {
            if (ex.Failure == ProviderFailure.InvalidKey) _pools[id].ReportInvalid(lease.KeyId, ex.Message);
            if (ex.Failure == ProviderFailure.RateLimited) _pools[id].ReportRateLimited(lease.KeyId, ex.RetryAfter);
            throw;
        }
    }
}
