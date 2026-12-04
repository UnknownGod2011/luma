namespace KeyboardWtf.Services;

// Luma: keyboard.wtf downloads Piper neural voices in the background. Luma does not ship or
// download Piper; TtsService therefore always selects its existing Windows SAPI backend.
// This adapter keeps TtsService's original code paths compiling without the downloader.
internal static class PiperInstaller
{
    public static string ActivePiperExe => null;
    public static string ActivePiperDir => null;
    public static string ActiveVoicesDir => null;
    public static string PiperBinarySource => "not shipped in Luma";
    public static string EnVoiceSource => "not shipped in Luma";
    public static string DeVoiceSource => "not shipped in Luma";
}
