namespace IcarusSaveBackup;

public static class AppLog
{
    private static readonly object Gate = new();
    private const int MaxBytes = 1_000_000;

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message) => Write("WARN", message, null);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataFolder);
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}";
            if (ex is not null)
            {
                line += $"{Environment.NewLine}{ex}";
            }

            lock (Gate)
            {
                TrimIfNeeded();
                File.AppendAllText(AppPaths.LogFile, line + Environment.NewLine);
            }
        }
        catch
        {
            // Logging must never take down the watcher.
        }
    }

    private static void TrimIfNeeded()
    {
        if (!File.Exists(AppPaths.LogFile))
        {
            return;
        }

        var info = new FileInfo(AppPaths.LogFile);
        if (info.Length < MaxBytes)
        {
            return;
        }

        var lines = File.ReadAllLines(AppPaths.LogFile);
        var keep = lines.Skip(Math.Max(0, lines.Length / 2));
        File.WriteAllLines(AppPaths.LogFile, keep);
    }
}
