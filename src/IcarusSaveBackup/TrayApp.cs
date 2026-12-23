using System.Runtime.InteropServices;

namespace IcarusSaveBackup;

public sealed class TrayApp : ApplicationContext
{
    private readonly HostForm _ui;
    private readonly NotifyIcon _tray;
    private readonly SaveWatcher _watcher;
    private readonly BackupService _backup;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _lastItem;
    private readonly ToolStripMenuItem _holdItem;
    private readonly ToolStripMenuItem _backupNowItem;
    private readonly ToolStripMenuItem _startupItem;
    private AppSettings _settings;
    private SettingsForm? _settingsForm;
    private RestoreForm? _restoreForm;
    private AutosaveOverlay? _overlay;
    private readonly System.Windows.Forms.Timer _overlayTimer;
    private bool _syncingHold;
    private string _overlayProspect = "—";
    private DateTime _overlayProspectAt;
    private string _lossWarning = "";
    private DateTime _lossWarningUntil;

    public TrayApp(AppSettings settings, BackupService backup)
    {
        _settings = settings;
        _backup = backup;
        _ui = new HostForm(RestoreTrayIcon)
        {
            Icon = AppIcon.Current
        };
        _ = _ui.Handle;

        _watcher = new SaveWatcher(settings, backup, SynchronizationContext.Current);
        _watcher.StatusChanged += OnStatus;
        _backup.Completed += OnBackupCompleted;

        _statusItem = new ToolStripMenuItem("Starting...") { Enabled = false };
        _lastItem = new ToolStripMenuItem("No backups yet") { Enabled = false };
        _holdItem = new ToolStripMenuItem("Hold backups")
        {
            Checked = settings.HoldBackups,
            CheckOnClick = true
        };
        _holdItem.CheckedChanged += (_, _) =>
        {
            if (_syncingHold)
            {
                return;
            }

            _settings.HoldBackups = _holdItem.Checked;
            AppConfig.Save(_settings);
            ApplyHoldUi();
            _watcher.SetHeld(_settings.HoldBackups);
        };
        _backupNowItem = new ToolStripMenuItem("Backup now", null, (_, _) => _watcher.RequestBackup("manual"));
        _startupItem = new ToolStripMenuItem("Start with Windows")
        {
            Checked = settings.StartWithWindows,
            CheckOnClick = true
        };
        _startupItem.CheckedChanged += (_, _) =>
        {
            _settings.StartWithWindows = _startupItem.Checked;
            AppConfig.Save(_settings);
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(_lastItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_holdItem);
        menu.Items.Add(_backupNowItem);
        var databaseBackup = menu.Items.Add("Back up database now...");
        menu.Opening += (_, _) => databaseBackup.Enabled = SqliteIndex.Enabled && !_watcher.IsHeld && !_copyingDatabase;
        databaseBackup.Click += async (_, _) => await BackupDatabaseAsync();
        menu.Items.Add("Icarus game saves management...", null, (_, _) => ShowRestore());
        menu.Items.Add("Open backup folder", null, (_, _) => OpenFolder(AppConfig.BackupFolder(_settings)));
        menu.Items.Add("Open Icarus saves", null, (_, _) => OpenFolder(AppConfig.WatchFolder(_settings)));
        menu.Items.Add("Open item kinds map", null, (_, _) => OpenFile(AppPaths.ItemKindsFile));
        menu.Items.Add("Settings...", null, (_, _) => ShowSettings());
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem($"Version {AppVersion.Display}") { Enabled = false });
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _tray = new NotifyIcon
        {
            Icon = AppIcon.TrayIcon(settings.HoldBackups),
            Visible = true,
            Text = settings.HoldBackups
                ? Trim($"Icarus Save Backup {AppVersion.Display} — On hold", 63)
                : Trim($"Icarus Save Backup {AppVersion.Display}", 63),
            BalloonTipIcon = ToolTipIcon.Info,
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => OpenFolder(AppConfig.BackupFolder(_settings));

        _overlayTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _overlayTimer.Tick += (_, _) =>
        {
            try
            {
                RefreshOverlay();
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Autosave overlay refresh failed: {ex.Message}");
            }
        };
        _overlayTimer.Start();

        ApplyHoldUi();
        ThreadPool.QueueUserWorkItem(_ => ItemKinds.TryUpdateFromWiki());
        _watcher.Start();
        AppConfig.ApplyStartup(_settings.StartWithWindows);
        if (_settings.BackupOnStart && !_settings.HoldBackups)
        {
            _watcher.RequestBackup("startup");
        }
    }

    private void RestoreTrayIcon()
    {
        void Apply()
        {
            try
            {
                _tray.Visible = false;
                _tray.Icon = AppIcon.TrayIcon(_settings.HoldBackups);
                _tray.Visible = true;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not restore the tray icon: {ex.Message}");
            }
        }

        if (_ui.IsHandleCreated && _ui.InvokeRequired)
        {
            _ui.BeginInvoke(Apply);
            return;
        }

        Apply();
    }

    private void ApplyHoldUi()
    {
        var held = _settings.HoldBackups;
        _backupNowItem.Enabled = !held;
        _tray.Icon = AppIcon.TrayIcon(held);
        RefreshOverlay();
        if (held)
        {
            _tray.Text = Trim($"Icarus Save Backup {AppVersion.Display} — On hold", 63);
            _statusItem.Text = "On hold — not watching";
        }
    }

    private void OnStatus(string text)
    {
        void Apply()
        {
            _statusItem.Text = Trim(text, 80);
            _tray.Text = Trim($"Icarus Save Backup — {text}", 63);
        }

        if (_ui.IsHandleCreated && _ui.InvokeRequired)
        {
            _ui.BeginInvoke(Apply);
            return;
        }

        Apply();
    }

    private void OnBackupCompleted(BackupResult result)
    {
        void Apply()
        {
            if (result.Success && result.SkippedUnchanged)
            {
                if (result.ProtectionChanged) _restoreForm?.NotifyBackup();
                _statusItem.Text = _watcher.IsHeld
                    ? "On hold — not watching"
                    : "Watching; last save already backed up";
                RefreshOverlay();
                return;
            }

            if (result.Success && result.ZipPath is not null)
            {
                var name = Path.GetFileName(result.ZipPath);
                _lastItem.Text = $"Last zip: {name} ({FormatSize(result.Bytes)})";
                _statusItem.Text = _watcher.IsHeld
                    ? "On hold — not watching"
                    : "Watching Icarus saves";
                var losses = ItemHistory.PlayerInventoryLosses();
                if (losses.Count > 0)
                {
                    _lossWarning = FormatPlayerLosses(losses);
                    _lossWarningUntil = DateTime.UtcNow.AddSeconds(30);
                    _tray.BalloonTipTitle = "Item lost from player";
                    _tray.BalloonTipText = _lossWarning;
                    _tray.ShowBalloonTip(4000);
                }
                else
                {
                    _tray.BalloonTipTitle = "Icarus save backed up";
                    _tray.BalloonTipText = $"{name}  {FormatSize(result.Bytes)}";
                    _tray.ShowBalloonTip(2500);
                }

                _overlayProspectAt = DateTime.MinValue;
                RefreshOverlay();
                _restoreForm?.NotifyBackup();
                return;
            }

            _statusItem.Text = Trim(result.Message, 80);
            _tray.BalloonTipTitle = "Icarus save backup";
            _tray.BalloonTipText = result.Message;
            _tray.ShowBalloonTip(4000);
        }

        if (_ui.InvokeRequired)
        {
            _ui.BeginInvoke(Apply);
            return;
        }

        Apply();
    }

    private bool _copyingDatabase;

    private async Task BackupDatabaseAsync()
    {
        _copyingDatabase = true;
        try
        {
            var settings = _settings;
            var path = await Task.Run(() => DatabaseBackup.Create(settings, manual: true));
            MessageBox.Show($"Database ZIP verified.\n\n{path}", "Icarus Save Backup",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Manual database backup failed: {ex.Message}");
            MessageBox.Show(ex.Message, "Database backup failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _copyingDatabase = false; }
    }

    private void ShowSettings()
    {
        if (_settingsForm is { Visible: true })
        {
            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SettingsForm(_settings);
        if (_settingsForm.ShowDialog() == DialogResult.OK)
        {
            _settings = _settingsForm.Settings;
            AppConfig.Save(_settings);
            _startupItem.Checked = _settings.StartWithWindows;
            _syncingHold = true;
            _holdItem.Checked = _settings.HoldBackups;
            _syncingHold = false;
            ApplyHoldUi();
            _watcher.UpdateSettings(_settings);
            ThreadPool.QueueUserWorkItem(_ => DatabaseBackup.RunDaily(_settings));
            RefreshOverlay();
        }

        _settingsForm.Dispose();
        _settingsForm = null;
    }

    private void ShowRestore()
    {
        if (_restoreForm is { Visible: true })
        {
            _restoreForm.Activate();
            return;
        }

        _restoreForm = new RestoreForm(_settings, _backup, _watcher);
        _restoreForm.ShowDialog();
        _restoreForm.Dispose();
        _restoreForm = null;
    }

    private void RefreshOverlay()
    {
        var warning = CurrentLossWarning();
        if ((!_settings.ShowAutosaveOverlay && warning is null) || !GameProcess.TryGetGameWindow(out var game))
        {
            _overlay?.HideOverlay();
            return;
        }

        _overlay ??= new AutosaveOverlay();
        _overlay.SetContent(
            _settings.HoldBackups,
            CurrentProspect(),
            FormatLastSave(_backup.LastSuccessUtc),
            warning);
        _overlay.MoveOver(game);
    }

    private string? CurrentLossWarning()
    {
        if (string.IsNullOrEmpty(_lossWarning) || DateTime.UtcNow >= _lossWarningUntil)
        {
            return null;
        }

        return _lossWarning;
    }

    private static string FormatPlayerLosses(IReadOnlyList<ItemChange> losses)
    {
        var names = losses
            .Select(loss => loss.Name)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var shown = names.Take(3).ToList();
        var extra = names.Count - shown.Count;
        var list = extra > 0
            ? string.Join(", ", shown) + $" +{extra}"
            : string.Join(", ", shown);
        return "Lost from player: " + list;
    }

    private string CurrentProspect()
    {
        if (DateTime.UtcNow - _overlayProspectAt < TimeSpan.FromSeconds(5))
        {
            return _overlayProspect;
        }

        try
        {
            var info = ProspectInfo.FromFolder(_watcher.WatchPath);
            _overlayProspect = string.IsNullOrWhiteSpace(info.Display) ? "—" : info.Display;
        }
        catch
        {
            // Keep the last known name.
        }

        _overlayProspectAt = DateTime.UtcNow;
        return _overlayProspect;
    }

    private static string FormatLastSave(DateTime? utc)
    {
        if (utc is null)
        {
            return "No zip";
        }

        var local = utc.Value.ToLocalTime();
        return local.Date == DateTime.Today
            ? local.ToString("HH:mm:ss")
            : local.ToString("MM-dd HH:mm");
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not open {path}.", ex);
        }
    }

    private static void OpenFile(string path)
    {
        try
        {
            ItemKinds.Flush();
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "{}");
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLog.Error($"Could not open {path}.", ex);
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:0} KB";
        }

        return $"{bytes / (1024.0 * 1024.0):0.0} MB";
    }

    private static string Trim(string text, int max)
    {
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    protected override void ExitThreadCore()
    {
        _overlayTimer.Stop();
        _overlayTimer.Dispose();
        _overlay?.Dispose();
        _watcher.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _ui.Dispose();
        base.ExitThreadCore();
    }

    private sealed class HostForm : Form
    {
        private const uint MsgfltAllow = 1;
        private readonly Action _taskbarCreated;
        private readonly int _taskbarCreatedMsg;

        public HostForm(Action taskbarCreated)
        {
            _taskbarCreated = taskbarCreated;
            _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            Size = new Size(0, 0);
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_taskbarCreatedMsg != 0)
            {
                ChangeWindowMessageFilterEx(Handle, (uint)_taskbarCreatedMsg, MsgfltAllow, IntPtr.Zero);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == _taskbarCreatedMsg)
            {
                _taskbarCreated();
            }

            base.WndProc(ref m);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr handle, uint message, uint action, IntPtr changeInfo);
    }
}
