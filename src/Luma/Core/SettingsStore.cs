using System.Text.Json;
using System.Text.Json.Serialization;

namespace Luma.Core;

/// <summary>
/// Owns the one Luma settings file. Writes are atomic (temp file + replace) and debounced.
/// Secrets never live here; API keys are in the DPAPI vault.
/// </summary>
public sealed class SettingsStore : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;
    private readonly object _gate = new();
    private Timer _debounce;
    private bool _dirty;

    public SettingsStore(string path = null)
    {
        _path = path ?? LumaPaths.Settings;
    }

    public LumaSettings Current { get; private set; } = new();

    /// <summary>Raised on the calling thread after any change is committed to memory.</summary>
    public event Action<string> Changed;

    public DateTime LastSavedUtc { get; private set; }

    public void Load()
    {
        try
        {
            if (File.Exists(_path))
                Current = JsonSerializer.Deserialize<LumaSettings>(File.ReadAllText(_path), Json) ?? new LumaSettings();
        }
        catch (Exception ex)
        {
            Log.Warn("Settings file could not be read; defaults used. " + ex.GetType().Name);
            try { File.Copy(_path, _path + ".corrupt", overwrite: true); } catch { }
            Current = new LumaSettings();
        }
        Current.Normalize();
        SaveNow();
    }

    /// <summary>Mutate settings and schedule a save. <paramref name="area"/> names the change.</summary>
    public void Update(string area, Action<LumaSettings> change)
    {
        lock (_gate)
        {
            change(Current);
            Current.Normalize();
            _dirty = true;
            _debounce ??= new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
            _debounce.Change(400, Timeout.Infinite);
        }
        Changed?.Invoke(area);
    }

    public void Touch(string area) => Update(area, _ => { });

    public void SaveNow()
    {
        string json;
        lock (_gate)
        {
            json = JsonSerializer.Serialize(Current, Json);
            _dirty = false;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
            LastSavedUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            Log.Warn("Settings save failed: " + ex.GetType().Name);
            lock (_gate) _dirty = true;
        }
    }

    /// <summary>Export settings without secrets (keys are never in this file; masks are dropped too).</summary>
    public string ExportNonSensitive()
    {
        var copy = JsonSerializer.Deserialize<LumaSettings>(JsonSerializer.Serialize(Current, Json), Json);
        foreach (var provider in copy.Providers.Values)
        {
            foreach (var key in provider.Keys)
                key.Mask = "";
        }
        return JsonSerializer.Serialize(copy, Json);
    }

    public void ResetNonSensitive(Action<LumaSettings> preserve)
    {
        Update("reset", settings =>
        {
            var fresh = new LumaSettings();
            fresh.Providers = settings.Providers; // key metadata must match vault contents
            fresh.OnboardingCompleted = settings.OnboardingCompleted;
            preserve?.Invoke(fresh);
            Current = fresh;
        });
    }

    public void Dispose()
    {
        _debounce?.Dispose();
        if (_dirty) SaveNow();
    }
}
