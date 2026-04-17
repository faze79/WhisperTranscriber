namespace WhisperTranscriber;

public static class Logger
{
    private static readonly object _lock = new();
    public static string LogPath { get; private set; } = "";

    public static void Init(string baseDir)
    {
        LogPath = Path.Combine(baseDir, "log.txt");
        try
        {
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 2_000_000)
                File.Delete(LogPath);
            Write("INFO", $"===== Avvio {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====");
            Write("INFO", $"OS: {Environment.OSVersion}, .NET: {Environment.Version}");
        }
        catch { }
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERROR", msg);
    public static void Error(string msg, Exception ex) => Write("ERROR", $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        if (string.IsNullOrEmpty(LogPath)) return;
        try
        {
            lock (_lock)
            {
                File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {msg}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
