using System.Text.Json.Serialization;
using KeyboardWtf.Services;

namespace Luma.Core;

public enum PetSize { ExtraSmall, Small, Medium, Large, ExtraLarge }
public enum PeekSide { Left, Right }
public enum MovementFrequency { Off, Calm, Normal, Lively }
public enum Personality { Gentle, Playful, Sleepy }
public enum FullscreenBehavior { Hide, Stay }
public enum AskMode { Smart, Guided }
public enum CustomInstructionInput { Typing, Voice }
public enum DetectionScope { Open, ForegroundOnly }
public enum NudgeFrequency { Off, Rare, Normal }
public enum ThemeChoice { System, Dark, Light }
public enum ProviderId { Gemini, OpenAI, Anthropic }

public sealed class PetSettings
{
    public PetSize Size { get; set; } = PetSize.Medium;
    public MovementFrequency Movement { get; set; } = MovementFrequency.Normal;
    public Personality Personality { get; set; } = Personality.Playful;
    public bool Sounds { get; set; } = false;
    public bool ReducedMotion { get; set; } = false;
    public bool Effects { get; set; } = true;
    public FullscreenBehavior Fullscreen { get; set; } = FullscreenBehavior.Hide;
    public bool LaunchAtLogin { get; set; } = true;
    public bool Visible { get; set; } = true;
    /// <summary>Placement: monitor device name and position relative to its work area (0..1).</summary>
    public string Monitor { get; set; }
    public double RelX { get; set; } = 0.86;
    public double RelY { get; set; } = 0.80;

    /// <summary>Exact crystal width in DIPs from the size slider; 0 means "use the preset".</summary>
    public double CustomWidth { get; set; }
    /// <summary>True once the user picks a size themselves. Until then Luma stays Extra Small.</summary>
    public bool SizeChosen { get; set; }
    /// <summary>Quick-settings pause: no autonomous walking. Dragging and controls still work.</summary>
    public bool WanderPaused { get; set; }

    /// <summary>"Hide Luma": tucked behind a screen edge with a small part peeking out.</summary>
    public bool Peeking { get; set; }
    public PeekSide PeekSide { get; set; } = PeekSide.Right;
    /// <summary>Where Luma stood (and whether it wandered) before it was tucked away.</summary>
    public double RestoreRelX { get; set; } = 0.86;
    public double RestoreRelY { get; set; } = 0.80;
    public bool RestoreWanderPaused { get; set; }

    public const double MinWidth = 44, MaxWidth = 150; // Large is the biggest size

    public static double PresetWidth(PetSize size) => size switch
    {
        PetSize.ExtraSmall => 56,
        PetSize.Small => 84,
        PetSize.Large or PetSize.ExtraLarge => 150, // ExtraLarge is no longer offered
        _ => 116,
    };

    [JsonIgnore]
    public double Width => CustomWidth > 0 ? Math.Clamp(CustomWidth, MinWidth, MaxWidth) : PresetWidth(Size);
}

public sealed class VoiceSettings
{
    public ProviderId TalkProvider { get; set; } = ProviderId.Gemini;
    public string LiveModel { get; set; } = "gemini-3.8-live";
    public bool SpeakReplies { get; set; } = true;
    public bool PreferTyping { get; set; } = false;
    /// <summary>For OpenAI/Anthropic talk: which speech-to-text path to use.</summary>
    public string SpeechInput { get; set; } = "openai";
    /// <summary>For OpenAI/Anthropic talk: "windows" (SAPI) or "openai" speech output.</summary>
    public string SpeechOutput { get; set; } = "windows";
    public int OutputDevice { get; set; } = -1;
}

public sealed class AskSettings
{
    public AskMode Mode { get; set; } = AskMode.Smart;
    public string Language { get; set; } = "";
    public CustomInstructionInput CustomInput { get; set; } = CustomInstructionInput.Typing;
    public ProviderId Provider { get; set; } = ProviderId.Gemini;
    public bool SnipWhenNoSelection { get; set; } = true;
}

public sealed class DistractionApp
{
    /// <summary>Executable file name, e.g. "mspaint.exe". Case-insensitive.</summary>
    public string Executable { get; set; } = "";
    /// <summary>Optional package family name for packaged apps.</summary>
    public string PackageFamily { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class DistractionSite
{
    public string Domain { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class FocusSettings
{
    public List<DistractionApp> Apps { get; set; } = new()
    {
        new DistractionApp { Executable = "mspaint.exe", DisplayName = "Paint", PackageFamily = "Microsoft.Paint_8wekyb3d8bbwe" },
    };
    public List<DistractionSite> Sites { get; set; } = new()
    {
        new DistractionSite { Domain = "instagram.com" },
        new DistractionSite { Domain = "netflix.com" },
    };
    public int FullDrainMinutes { get; set; } = 90;
    public int StudyMinutes { get; set; } = 25;
    public DetectionScope Scope { get; set; } = DetectionScope.Open;
    public NudgeFrequency Nudges { get; set; } = NudgeFrequency.Rare;
    public bool Enabled { get; set; } = true;
    public bool FlyToClose { get; set; } = true;
}

public sealed class ProviderKeyInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Mask { get; set; } = "";
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class ProviderSettings
{
    public List<ProviderKeyInfo> Keys { get; set; } = new();
    public string PreferredKeyId { get; set; }
    public string TextModel { get; set; }
    /// <summary>User-declared: keys belong to different provider projects (separate quotas).</summary>
    public bool SeparateProjects { get; set; }
}

public sealed class KiroSettings
{
    public string WorkspaceRoot { get; set; } = "";
    public string ExecutableOverride { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Model id for delegated jobs, as reported by the signed-in Kiro CLI. Empty = Kiro's own default.</summary>
    public string ModelId { get; set; } = "";
    public string ModelLabel { get; set; } = "";
}

public sealed class PrivacySettings
{
    public bool FocusMonitoring { get; set; } = true;
    public bool BrowserReporting { get; set; } = true;
}

public sealed class LumaSettings
{
    public int Version { get; set; } = 1;
    public ThemeChoice Theme { get; set; } = ThemeChoice.Dark;
    public bool HighContrast { get; set; }
    public bool OnboardingCompleted { get; set; }
    public int OnboardingStep { get; set; }
    public PetSettings Pet { get; set; } = new();
    public VoiceSettings Voice { get; set; } = new();
    public AskSettings Ask { get; set; } = new();
    public FocusSettings Focus { get; set; } = new();
    public Dictionary<ProviderId, ProviderSettings> Providers { get; set; } = new()
    {
        // Current documented IDs (checked 4 Dec 2026). Users can pick any model their key lists.
        [ProviderId.Gemini] = new ProviderSettings { TextModel = "gemini-3.6-flash" },
        [ProviderId.OpenAI] = new ProviderSettings { TextModel = "gpt-6-luna" },
        [ProviderId.Anthropic] = new ProviderSettings { TextModel = "claude-sonnet-5-5" },
    };
    public KiroSettings Kiro { get; set; } = new();
    public PrivacySettings Privacy { get; set; } = new();
    /// <summary>Settings consumed by the reused keyboard.wtf engine.</summary>
    public AppSettings Engine { get; set; } = new();

    public ProviderSettings Provider(ProviderId id)
    {
        Providers ??= new();
        if (!Providers.TryGetValue(id, out var settings) || settings == null)
            Providers[id] = settings = new ProviderSettings();
        settings.Keys ??= new();
        return settings;
    }

    public void Normalize()
    {
        Pet ??= new();
        Voice ??= new();
        Ask ??= new();
        Focus ??= new();
        Focus.Apps ??= new();
        Focus.Sites ??= new();
        Focus.FullDrainMinutes = Math.Clamp(Focus.FullDrainMinutes, 5, 600);
        Focus.StudyMinutes = Math.Clamp(Focus.StudyMinutes, 5, 240);
        Kiro ??= new();
        Privacy ??= new();
        Engine ??= new();
        Engine.Hotkeys ??= HotkeySettings.Defaults();
        foreach (ProviderId id in Enum.GetValues<ProviderId>())
            Provider(id);
        Pet.RelX = double.IsFinite(Pet.RelX) ? Math.Clamp(Pet.RelX, 0, 1) : 0.86;
        Pet.RelY = double.IsFinite(Pet.RelY) ? Math.Clamp(Pet.RelY, 0, 1) : 0.8;
        Pet.RestoreRelX = double.IsFinite(Pet.RestoreRelX) ? Math.Clamp(Pet.RestoreRelX, 0, 1) : 0.86;
        Pet.RestoreRelY = double.IsFinite(Pet.RestoreRelY) ? Math.Clamp(Pet.RestoreRelY, 0, 1) : 0.8;
        // Hiding Luma now means peeking from a screen edge; a pet that was fully hidden comes back peeking.
        if (!Pet.Visible) { Pet.Visible = true; Pet.Peeking = true; }
        // A tiny, quiet companion by default: Extra Small until the user deliberately picks a size.
        if (!Pet.SizeChosen) { Pet.Size = PetSize.ExtraSmall; Pet.CustomWidth = 0; }
        if (Pet.Size == PetSize.ExtraLarge) Pet.Size = PetSize.Large; // the XL size was removed
        if (!double.IsFinite(Pet.CustomWidth) || Pet.CustomWidth < 0) Pet.CustomWidth = 0;
        if (Pet.CustomWidth > 0) Pet.CustomWidth = Math.Clamp(Pet.CustomWidth, PetSettings.MinWidth, PetSettings.MaxWidth);
        // v2: Jarvis runs routine actions without asking (the user can switch back to Ask first on the Voice page).
        if (Version < 2) { Engine.JarvisPermissionMode = KeyboardWtf.Services.JarvisPermissionMode.AutoExecute; Version = 2; }
        if (string.IsNullOrWhiteSpace(Voice.LiveModel))
            Voice.LiveModel = "gemini-3.8-live";
    }
}
