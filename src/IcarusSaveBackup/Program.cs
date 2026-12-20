namespace IcarusSaveBackup;

internal static class Program
{
    private const string MutexName = "Local\\IcarusSaveBackup.SingleInstance";

    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        ApplicationConfiguration.Initialize();

        var backupNow = args.Any(arg => string.Equals(arg, "--backup-now", StringComparison.OrdinalIgnoreCase));
        var headless = args.Any(arg => string.Equals(arg, "--headless", StringComparison.OrdinalIgnoreCase));

        var settings = AppConfig.Load();
        AppConfig.Normalize(settings);
        ItemKinds.Flush();
        var backup = new BackupService(settings);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                ItemHistory.EnsureBackfill(AppConfig.BackupFolder(settings));
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Item history backfill failed: {ex.Message}");
            }
        });

        if (backupNow)
        {
            if (settings.HoldBackups)
            {
                const string held = "Backups are on hold in settings; nothing was written.";
                Console.WriteLine(held);
                if (!headless)
                {
                    MessageBox.Show(held, "Icarus Save Backup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }

                return 1;
            }

            var result = backup.Run("command-line");
            Console.WriteLine(result.Message);
            if (!headless)
            {
                MessageBox.Show(
                    result.Message,
                    "Icarus Save Backup",
                    MessageBoxButtons.OK,
                    result.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }

            return result.Success ? 0 : 1;
        }

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var created);
        if (!created)
        {
            if (!headless)
            {
                MessageBox.Show(
                    "Icarus Save Backup is already running in the tray.",
                    "Icarus Save Backup",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            return 0;
        }

        Directory.CreateDirectory(AppConfig.BackupFolder(settings));
        backup.MigrateLooseZips();
        AppLog.Info(headless ? "Started headless watcher." : "Started tray watcher.");

        if (headless)
        {
            using var watcher = new SaveWatcher(settings, backup);
            watcher.Start();
            if (settings.BackupOnStart && !settings.HoldBackups)
            {
                watcher.RequestBackup("startup");
            }

            var done = new ManualResetEventSlim(false);
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                done.Set();
            };
            done.Wait();
            return 0;
        }

        Application.Run(new TrayApp(settings, backup));
        return 0;
    }
}
