namespace Luma.Core;

/// <summary>
/// Minimal logging contract shared by all Luma modules. The host routes it to the reused
/// keyboard.wtf AppLog (%LOCALAPPDATA%\Luma\logs). Never pass secrets, keys, prompts with
/// user content, or full URLs here.
/// </summary>
public static class Log
{
    public static Action<string, string> Sink { get; set; }

    public static void Info(string message) => Sink?.Invoke("INFO", message);

    public static void Warn(string message) => Sink?.Invoke("WARN", message);

    public static void Error(string message, Exception ex = null) =>
        Sink?.Invoke("ERROR", ex == null ? message : message + ": " + ex.GetType().Name + ": " + ex.Message);
}
