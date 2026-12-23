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

            StartHistory(backup, interactive: false, oneShot: true);
            var result = backup.Run("command-line");
            DatabaseBackup.RunDaily(settings);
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
        // Keep automatic backups running even if nobody answers the first-run prompt at login.
        var waitingForSetup = !headless && settings.UseSqlite && !File.Exists(AppPaths.DatabaseFile);
        var tray = waitingForSetup ? new TrayApp(settings, backup) : null;
        StartHistory(backup, interactive: !headless);
        using var daily = new System.Threading.Timer(_ => DatabaseBackup.RunDaily(backup.Settings),
            null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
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

        Application.Run(tray ?? new TrayApp(settings, backup));
        return 0;
    }

    private static void StartHistory(BackupService backup, bool interactive, bool oneShot = false)
    {
        var settings = backup.Settings;
        if (settings.UseSqlite)
        {
            var path = AppPaths.DatabaseFile;
            var missing = !File.Exists(path);
            var initialize = !missing || (interactive && MessageBox.Show(
                $"Initialize a local SQLite database for item history and inventory?\n\n{path}\n\n" +
                "Yes imports existing files and saves future inventories and item history in SQLite. " +
                "No uses files for this session. ZIP backups stay independent.",
                "Icarus Save Backup · Database setup", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) == DialogResult.Yes);

            if (initialize && !ItemHistory.StartDatabase(path, create: missing) && interactive)
            {
                MessageBox.Show("SQLite could not start. ZIP backups will continue. File mode may show incomplete history. " +
                    $"Keep the original database.\n\nSee {AppPaths.LogFile} for details.",
                    "Icarus Save Backup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        var folder = AppConfig.BackupFolder(settings);
        backup.ConsolidateHistory();
        void Prepare()
        {
            try
            {
                ItemHistory.EnsureBackfill(folder);
                if (!oneShot) InventoryReader.ImportInventories(folder);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Item data import failed: {ex.Message}");
            }
            if (!oneShot) DatabaseBackup.RunDaily(backup.Settings);
        }
        if (oneShot) Prepare();
        else ThreadPool.QueueUserWorkItem(_ => Prepare());
    }
}
