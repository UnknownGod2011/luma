namespace Luma.Core;
/// <summary>Luma-owned locations. Nothing here is shared with keyboard.wtf or Cursivis.</summary>
public static class LumaPaths
{
    private static readonly string DefaultAppData = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Luma");
    /// <summary>Tests point Luma at a temporary folder so they never touch the user's real data.</summary>
    internal static string TestRoot { get; set; }
    public static string AppData => TestRoot ?? DefaultAppData;
    public static string Settings => Path.Combine(AppData, "settings.json");
    public static string Energy => Path.Combine(AppData, "energy.json");
    public static string StudyHistory => Path.Combine(AppData, "study-history.json");
    public static string Vault => Path.Combine(AppData, "keys");
    public static string Jobs => Path.Combine(AppData, "kiro-jobs");
    public static string Logs => Path.Combine(AppData, "logs");
    public static string DefaultWorkspaceRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Luma", "Workspaces");
    public const string InstanceMutex = @"Local\Luma.Desktop.Instance";
    public const string ActivationPipe = "luma.activate.v1";
    public const string RunValueName = "Luma";
}
