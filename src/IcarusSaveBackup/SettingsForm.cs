namespace IcarusSaveBackup;

public sealed class SettingsForm : Form
{
    private readonly TextBox _watch;
    private readonly TextBox _backup;
    private readonly NumericUpDown _debounce;
    private readonly NumericUpDown _keep;
    private readonly CheckBox _includeBackups;
    private readonly CheckBox _holdBackups;
    private readonly CheckBox _startWithWindows;
    private readonly CheckBox _backupOnStart;
    private readonly CheckBox _showOverlay;

    public AppSettings Settings { get; }

    public SettingsForm(AppSettings current)
    {
        Settings = current.Copy();

        Text = $"Icarus Save Backup  ·  {AppVersion.Display}";
        Icon = AppIcon.Current;
        ShowIcon = true;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(620, 560);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(16, 16, 16, 12)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var body = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Margin = Padding.Empty
        };
        var fields = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 9
        };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var i = 0; i < fields.RowCount; i++)
        {
            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        var header = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 12)
        };
        header.Controls.Add(new PictureBox
        {
            Image = AppIcon.Current.ToBitmap(),
            SizeMode = PictureBoxSizeMode.Zoom,
            Size = new Size(32, 32),
            Margin = new Padding(0, 0, 10, 0)
        });
        header.Controls.Add(new Label
        {
            Text = "Settings",
            AutoSize = true,
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 4, 12, 0)
        });
        header.Controls.Add(new Label
        {
            Text = AppVersion.Display,
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 8, 0, 0)
        });
        fields.Controls.Add(header, 0, 0);
        fields.SetColumnSpan(header, 3);

        _watch = PathBox(Settings.WatchFolder);
        _backup = PathBox(Settings.BackupFolder);
        _debounce = NumberBox(Settings.DebounceSeconds, 2, 120);
        _keep = NumberBox(Settings.KeepCount, 1, 5000);
        _includeBackups = Check("Also zip Icarus .backup / .old files", Settings.IncludeGameBackups);
        _holdBackups = Check("Hold backups from the start (stop watching and zipping)", Settings.HoldBackups);
        _startWithWindows = Check("Start with Windows", Settings.StartWithWindows);
        _backupOnStart = Check("Write a zip when this app starts", Settings.BackupOnStart);
        _showOverlay = Check("Show a small auto-save badge over Icarus", Settings.ShowAutosaveOverlay);

        AddRow(fields, 1, "Icarus save folder", _watch, Browse(_watch));
        AddRow(fields, 2, "Backup folder", _backup, Browse(_backup));
        AddRow(fields, 3, "Wait after save (sec)", _debounce, null);
        AddRow(fields, 4, "Unprotected ZIPs to keep", _keep, null);

        var checks = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Margin = new Padding(0, 8, 0, 0)
        };
        checks.Controls.Add(_includeBackups);
        checks.Controls.Add(_holdBackups);
        checks.Controls.Add(_startWithWindows);
        checks.Controls.Add(_backupOnStart);
        checks.Controls.Add(_showOverlay);
        fields.Controls.Add(checks, 0, 5);
        fields.SetColumnSpan(checks, 3);

        var mapGroup = new GroupBox
        {
            Text = "Where to show the interactive map",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 12, 0, 0),
            Padding = new Padding(12, 6, 12, 8)
        };
        var mapRows = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 2
        };
        mapRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        mapRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var manageMap = new ComboBox
        {
            AccessibleName = "Map position in Save management",
            AutoSize = true,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FormattingEnabled = true
        };
        manageMap.Format += (_, e) => e.Value = e.ListItem switch
        {
            MapPosition.Top => "Above the tabs",
            MapPosition.Right => "To the right of the tabs",
            _ => "Below the tabs"
        };
        foreach (var position in Enum.GetValues<MapPosition>())
        {
            manageMap.Items.Add(position);
        }
        manageMap.SelectedItem = Settings.ManageMapPosition;
        var lossMap = new ComboBox
        {
            AccessibleName = "Map position in Lost items",
            AutoSize = true,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        lossMap.Items.AddRange(["To the right of the results", "Hide the map"]);
        lossMap.SelectedIndex = Settings.ShowLossMap ? 0 : 1;
        AddRow(mapRows, 0, "Save management", manageMap, null);
        AddRow(mapRows, 1, "Lost items", lossMap, null);
        mapGroup.Controls.Add(mapRows);
        fields.Controls.Add(mapGroup, 0, 6);
        fields.SetColumnSpan(mapGroup, 3);

        var rules = Section(fields, 7, "Automatic protection · reasons appear in backup notes");
        var death = Check("Before character death", Settings.ProtectDeath);
        var mount = Check("Before a mount disappears", Settings.ProtectMountLoss);
        var items = Check("Before inventory loss", Settings.ProtectInventoryLoss);
        var pieces = Check("Before building loss", Settings.ProtectBuildingLoss);
        var first = Check("First backup of a prospect", Settings.ProtectFirstProspect);
        var level = Check("After reaching a new level", Settings.ProtectLevelUp);
        var start = Check("First save of a game session", Settings.ProtectSessionStart);
        var end = Check("Last save of a game session", Settings.ProtectSessionEnd);
        rules.Controls.Add(death, 0, 0);
        rules.Controls.Add(mount, 1, 0);
        rules.Controls.Add(items, 0, 1);
        rules.Controls.Add(pieces, 1, 1);
        rules.Controls.Add(first, 0, 2);
        rules.Controls.Add(level, 1, 2);
        rules.Controls.Add(start, 0, 3);
        rules.Controls.Add(end, 1, 3);
        var threshold = NumberBox(Settings.LossPercent, 1, 100);
        var count = NumberBox(Settings.AutoProtectCount, 1, 5000);
        var days = NumberBox(Settings.AutoProtectDays, 1, 3650);
        AddRow(rules, 4, "Inventory or building loss (%)", threshold, null);
        AddRow(rules, 5, "Auto-protected saves to keep", count, null);
        AddRow(rules, 6, "Protection duration (days)", days, null);

        var database = Section(fields, 8, "SQLite storage and backups");
        var useSqlite = Check("Use SQLite for item history and inventory (next startup)", Settings.UseSqlite);
        database.Controls.Add(useSqlite, 0, 0);
        database.SetColumnSpan(useSqlite, 2);
        var daily = Check("Back up daily as a ZIP in the DatabaseBackups folder", Settings.BackupDatabaseDaily);
        database.Controls.Add(daily, 0, 1);
        database.SetColumnSpan(daily, 2);
        var copies = NumberBox(Settings.DatabaseCopies, 1, 365);
        AddRow(database, 2, "Daily copies to keep", copies, null);
        body.Controls.Add(fields);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Padding = new Padding(0, 10, 0, 0)
        };
        var cancel = ActionButton("Cancel", DialogResult.Cancel);
        var ok = ActionButton("Save", DialogResult.OK);
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        root.Controls.Add(body, 0, 0);
        root.Controls.Add(buttons, 0, 1);
        Controls.Add(root);
        AcceptButton = ok;
        CancelButton = cancel;

        // Measure after WinForms has applied the monitor's font and DPI. Only the
        // settings body scrolls if the full dialog won't fit on the screen.
        Load += (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            var neededWidth = Width - body.Width + checks.PreferredSize.Width + SystemInformation.VerticalScrollBarWidth;
            Width = Math.Min(Math.Max(Width, neededWidth), area.Width);
            var height = Height - body.ClientSize.Height + fields.Height;
            Height = Math.Min(height, area.Height);
        };

        ok.Click += (_, _) =>
        {
            Settings.WatchFolder = _watch.Text.Trim();
            Settings.BackupFolder = _backup.Text.Trim();
            Settings.DebounceSeconds = (int)_debounce.Value;
            Settings.KeepCount = (int)_keep.Value;
            Settings.IncludeGameBackups = _includeBackups.Checked;
            Settings.HoldBackups = _holdBackups.Checked;
            Settings.StartWithWindows = _startWithWindows.Checked;
            Settings.BackupOnStart = _backupOnStart.Checked;
            Settings.ShowAutosaveOverlay = _showOverlay.Checked;
            Settings.UseSqlite = useSqlite.Checked;
            Settings.BackupDatabaseDaily = daily.Checked;
            Settings.DatabaseCopies = (int)copies.Value;
            Settings.ProtectDeath = death.Checked;
            Settings.ProtectMountLoss = mount.Checked;
            Settings.ProtectInventoryLoss = items.Checked;
            Settings.ProtectBuildingLoss = pieces.Checked;
            Settings.ProtectFirstProspect = first.Checked;
            Settings.ProtectLevelUp = level.Checked;
            Settings.ProtectSessionStart = start.Checked;
            Settings.ProtectSessionEnd = end.Checked;
            Settings.LossPercent = (int)threshold.Value;
            Settings.AutoProtectCount = (int)count.Value;
            Settings.AutoProtectDays = (int)days.Value;
            Settings.ManageMapPosition = manageMap.SelectedItem is MapPosition position ? position : MapPosition.Bottom;
            Settings.ShowLossMap = lossMap.SelectedIndex == 0;
            AppConfig.Normalize(Settings);
            if (BackupHashes.InsideWatchFolder(Settings))
            {
                DialogResult = DialogResult.None;
                MessageBox.Show(this, "Choose a backup folder outside the Icarus save folder so backups and hashes stay separate from game files.",
                    "Backup folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _backup.Focus();
            }
        };
    }

    private static TableLayoutPanel Section(TableLayoutPanel fields, int row, string text)
    {
        var group = new GroupBox
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0), Padding = new Padding(12, 6, 12, 8)
        };
        var layout = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        group.Controls.Add(layout);
        fields.Controls.Add(group, 0, row);
        fields.SetColumnSpan(group, 3);
        return layout;
    }

    private static void AddRow(TableLayoutPanel layout, int row, string label, Control field, Control? extra)
    {
        layout.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 0, 12, 0)
        }, 0, row);
        field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        field.Margin = new Padding(0, 4, 8, 4);
        layout.Controls.Add(field, 1, row);
        if (extra is not null)
        {
            extra.Margin = new Padding(0, 4, 0, 4);
            layout.Controls.Add(extra, 2, row);
        }
        else if (layout.ColumnCount > 2)
        {
            layout.SetColumnSpan(field, 2);
        }
    }

    private static TextBox PathBox(string value) => new()
    {
        Text = value,
        Width = 280
    };

    private static NumericUpDown NumberBox(int value, int min, int max) => new()
    {
        Minimum = min,
        Maximum = max,
        Value = Math.Clamp(value, min, max),
        Width = 80
    };

    private static CheckBox Check(string text, bool isChecked) => new()
    {
        Text = text,
        AutoSize = true,
        Checked = isChecked,
        Margin = new Padding(0, 4, 0, 4)
    };

    private static Button ActionButton(string text, DialogResult result) => new()
    {
        Text = text,
        DialogResult = result,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(104, 34),
        Margin = new Padding(8, 0, 0, 0),
        UseVisualStyleBackColor = true
    };

    private Button Browse(TextBox target)
    {
        var button = new Button
        {
            Text = "Browse",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(88, 28),
            Anchor = AnchorStyles.Right,
            UseVisualStyleBackColor = true
        };
        button.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                SelectedPath = Directory.Exists(AppPaths.Expand(target.Text))
                    ? AppPaths.Expand(target.Text)
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                ShowNewFolderButton = true
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                target.Text = dialog.SelectedPath;
            }
        };
        return button;
    }
}
