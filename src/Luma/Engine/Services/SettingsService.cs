namespace KeyboardWtf.Services;

using System.Text.Json.Serialization;
using KeyboardWtf.Models;

// Luma: trimmed from keyboard.wtf SettingsService. Only the members used by the reused
// Jarvis engine remain (permissions, workflows, browser preference, browser automation,
// voice/tone). Dictation, destinations, webhooks and per-provider key fields are removed:
// Luma stores keys in its DPAPI KeyVault and persists these engine settings inside its own
// single settings file (%LOCALAPPDATA%\Luma\settings.json) through the attached save hook.

public enum JarvisPermissionMode
{
    AlwaysAsk,
    AutoExecute
}

public sealed class JarvisWorkflowSettings
{
    public string Name { get; set; } = "";
    public string Apps { get; set; } = "";
    public string Urls { get; set; } = "";
    public string Folder { get; set; } = "";
}

public sealed class HotkeySettings
{
    // Luma: exactly two primary shortcuts. "Jarvis" keeps its name because the reused
    // Live engine reads it for spoken hints; it is Luma's Talk shortcut.
    public string Jarvis { get; set; } = "Ctrl+Alt+Q";
    public string Ask { get; set; } = "Ctrl+Alt+L";

    public static HotkeySettings Defaults() => new();
}

public sealed class AppSettings
{
    public int MicrophoneDevice { get; set; } = -1;
    public string Language { get; set; } = "auto";
    public HotkeySettings Hotkeys { get; set; } = HotkeySettings.Defaults();
    public AssistantTone AssistantTone { get; set; } = AssistantTone.Friendly;
    public string GeminiVoice { get; set; } = "Leda";
    public List<JarvisWorkflowSettings> JarvisWorkflows { get; set; } = new();
    // Luma: routine actions run without asking by default; shutdown/restart/sleep/lock/Wi-Fi-off still confirm.
    public JarvisPermissionMode JarvisPermissionMode { get; set; } = JarvisPermissionMode.AutoExecute;
    public string PreferredBrowser { get; set; } = "";
    public string AssistantName { get; set; } = "Jarvis";
    public bool BrowserAutomationEnabled { get; set; }
    public int BrowserAutomationConsentVersion { get; set; }
    public string BrowserAutomationModel { get; set; } = "gemini-3.1-flash-lite-preview";
    public bool BrowserAutomationMemoryEnabled { get; set; }
}

public sealed class SettingsService
{
    public const int CurrentBrowserAutomationConsentVersion = 1;

    public static readonly IReadOnlyDictionary<string, string> GeminiVoices =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Kore"] = "Firm",
            ["Orus"] = "Firm",
            ["Puck"] = "Upbeat",
            ["Charon"] = "Informative",
            ["Aoede"] = "Breezy",
            ["Zephyr"] = "Bright",
            ["Leda"] = "Youthful",
            ["Fenrir"] = "Excitable",
            ["Achird"] = "Friendly",
            ["Gacrux"] = "Mature",
            ["Sulafat"] = "Warm",
            ["Iapetus"] = "Clear",
        };

    // Luma: Luma-owned data directory; never shared with keyboard.wtf.
    public static string AppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Luma");

    private Action _save = () => { };

    public AppSettings Current { get; private set; } = new();

    [JsonIgnore]
    public bool HasBrowserAutomationConsent =>
        Current.BrowserAutomationConsentVersion >= CurrentBrowserAutomationConsentVersion;

    /// <summary>Luma: binds the engine view to the object stored in Luma's settings file.</summary>
    public void Attach(AppSettings settings, Action save)
    {
        Current = settings ?? new AppSettings();
        Current.Hotkeys ??= HotkeySettings.Defaults();
        Current.JarvisWorkflows ??= new List<JarvisWorkflowSettings>();
        Current.GeminiVoice = SanitizeGeminiVoice(Current.GeminiVoice);
        if (string.IsNullOrWhiteSpace(Current.BrowserAutomationModel))
            Current.BrowserAutomationModel = "gemini-3.1-flash-lite-preview";
        _save = save ?? (() => { });
        ApplyToState();
    }

    public void Save()
    {
        ApplyToState();
        _save();
    }

    public void ApplyToState()
    {
        KeyboardWtfState.SelectedLanguage = Current.Language ?? "auto";
        KeyboardWtfState.SelectedMicrophoneIndex = Current.MicrophoneDevice;
        KeyboardWtfState.AssistantName = string.IsNullOrWhiteSpace(Current.AssistantName) ? "Jarvis" : Current.AssistantName.Trim();
        KeyboardWtfState.AssistantTone = Current.AssistantTone;
        KeyboardWtfState.GeminiVoice = SanitizeGeminiVoice(Current.GeminiVoice);
    }

    public void SaveJarvisPermissionMode(JarvisPermissionMode value) { Current.JarvisPermissionMode = value; Save(); }
    public void SaveBrowserAutomationEnabled(bool value)
    {
        Current.BrowserAutomationEnabled = value && HasBrowserAutomationConsent;
        Save();
    }
    public void SaveBrowserAutomationConsent(bool accepted)
    {
        Current.BrowserAutomationConsentVersion = accepted ? CurrentBrowserAutomationConsentVersion : 0;
        if (!accepted)
            Current.BrowserAutomationEnabled = false;
        Save();
    }
    public void SaveBrowserAutomationModel(string value)
    {
        var model = (value ?? "").Trim();
        Current.BrowserAutomationModel = model.Length is > 0 and <= 80 ? model : "gemini-3.1-flash-lite-preview";
        Save();
    }
    public void SaveBrowserAutomationMemoryEnabled(bool value) { Current.BrowserAutomationMemoryEnabled = value; Save(); }
    public void SavePreferredBrowser(string value)
    {
        Current.PreferredBrowser = BrowserLauncherService.NormalizeBrowser(value);
        Save();
    }

    public JarvisWorkflowSettings SaveWorkflow(string name, string apps, string urls, string folder)
    {
        var cleanName = CleanInline(name, 48);
        if (string.IsNullOrWhiteSpace(cleanName))
            throw new InvalidOperationException("Workflow name is required.");
        if (string.IsNullOrWhiteSpace(apps) && string.IsNullOrWhiteSpace(urls) && string.IsNullOrWhiteSpace(folder))
            throw new InvalidOperationException("A workflow needs at least one app, website, or folder.");

        Current.JarvisWorkflows ??= new List<JarvisWorkflowSettings>();
        var workflow = Current.JarvisWorkflows.FirstOrDefault(w =>
            string.Equals(w.Name, cleanName, StringComparison.OrdinalIgnoreCase));
        if (workflow == null)
        {
            workflow = new JarvisWorkflowSettings { Name = cleanName };
            Current.JarvisWorkflows.Add(workflow);
        }

        workflow.Apps = CleanInline(apps, 300);
        workflow.Urls = CleanInline(urls, 800);
        workflow.Folder = CleanInline(folder, 260);
        Save();
        return workflow;
    }

    public bool DeleteWorkflow(string name)
    {
        var removed = Current.JarvisWorkflows?.RemoveAll(w =>
            string.Equals(w.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed)
            Save();
        return removed;
    }

    public static string SanitizeGeminiVoice(string value) =>
        GeminiVoices.ContainsKey(value ?? "") ? value.Trim() : "Leda";

    private static string CleanInline(string value, int maxLength)
    {
        var clean = string.Join(" ", (value ?? "")
            .ReplaceLineEndings(" ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return clean.Length <= maxLength ? clean : clean[..maxLength].Trim();
    }
}
