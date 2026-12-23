using System.Drawing.Drawing2D;

namespace IcarusSaveBackup;

public sealed class RestoreForm : Form
{
    private const string WindowTitle = "Icarus game saves management";
    private const int FlagBoxSize = 14;
    private static readonly TextFormatFlags TextFlags =
        TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

    private readonly BackupService _backup;
    private readonly SaveWatcher _watcher;
    private readonly AppSettings _settings;
    private readonly TreeView _tree;
    private readonly ContextMenuStrip _groupMenu = new() { ShowImageMargin = false };
    private readonly BackupFilters _filters = new();
    private List<HistoryZip> _all = [];
    private CancellationTokenSource? _search;
    private readonly ContextMenuStrip _backupMenu = new() { ShowImageMargin = false };
    private readonly SplitContainer _split;
    private readonly bool _mapOnRight;
    private readonly TabControl _pages = new() { Dock = DockStyle.Fill, Padding = new Point(16, 6) };
    private readonly LossPanel _lost;
    private readonly TabControl _tabs;
    private readonly TacticalMapPanel _map = new();
    private bool _mapUpdateQueued;
    private readonly SaveStatsPanel _stats;
    private readonly InventoryPanel _inventory;
    private readonly ItemHistoryPanel _history;
    private readonly Label _status;
    private readonly Button _restore;
    private readonly Button _delete;
    private readonly ToolStripMenuItem _deleteSelectedItem;
    private readonly ToolStripMenuItem _deleteAllItem;
    private bool _syncingFlags;

    public RestoreForm(AppSettings settings, BackupService backup, SaveWatcher watcher)
    {
        _settings = settings;
        _backup = backup;
        _watcher = watcher;
        _mapOnRight = settings.ManageMapPosition == MapPosition.Right;

        Text = $"{WindowTitle}  ·  {AppVersion.Display}";
        Icon = AppIcon.Current;
        ShowIcon = true;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        MinimumSize = new Size(1100, 620);
        ApplySavedBounds();

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12, 10, 12, 8)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var treeHost = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 4, 0, 8)
        };
        treeHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        treeHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var treeHint = new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 0, 0, 6),
            Text = "Select a dated backup to restore everything. Expand it to choose user data or one prospect. The checkbox flags the entire backup."
        };
        treeHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        treeHost.Controls.Add(treeHint, 0, 0);
        treeHost.Resize += (_, _) => treeHint.MaximumSize = new Size(Math.Max(100, treeHost.ClientSize.Width - 6), 0);

        _tree = new TreeView
        {
            Dock = DockStyle.Fill,
            HideSelection = false,
            FullRowSelect = true,
            CheckBoxes = false,
            DrawMode = TreeViewDrawMode.OwnerDrawText,
            ShowLines = true,
            ShowPlusMinus = true,
            ShowRootLines = true,
            ShowNodeToolTips = true,
            BorderStyle = BorderStyle.FixedSingle
        };
        _tree.DrawNode += OnDrawNode;
        _groupMenu.Items.Add("Verify SHA-256", null, (_, _) => VerifySelected());
        _groupMenu.Items.Add("Restore this selection...", null, (_, _) => RestoreSelected());
        _tree.MouseDown += OnTreeMouseDown;
        _tree.MouseMove += (_, e) =>
        {
            var node = _tree.GetNodeAt(e.Location);
            _tree.Cursor = node?.Tag is HistoryZip zip && IsNoteHit(node, zip, e.Location)
                ? Cursors.Hand : Cursors.Default;
        };
        _tree.NodeMouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.Node?.Tag is not HistoryZip zip) return;
            if (IsNoteHit(e.Node, zip, e.Location)) ShowNote(zip);
            else if (!IsFlagHit(e.Node, zip, e.Location) && e.Node.Bounds.Contains(e.Location))
                e.Node.Expand();
        };
        _tree.AfterSelect += (_, _) =>
        {
            if (_syncingFlags) return;
            _backupMenu.Close();
            _groupMenu.Close();
            UpdateButtons();
            ShowSelectedStats();
        };
        _tree.NodeMouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.Node?.Tag is RestoreGroup) RestoreSelected();
        };
        _tree.KeyDown += OnTreeKeyDown;
        var noteItem = _backupMenu.Items.Add("Add note...", null, (_, _) =>
        {
            if (SelectedZip() is { } zip) EditNote(zip);
        });
        var flagItem = _backupMenu.Items.Add("Flag backup", null, (_, _) =>
        {
            if (_tree.SelectedNode is { Tag: HistoryZip zip })
            {
                ToggleFlag(zip);
            }
        });
        var release = _backupMenu.Items.Add("Remove automatic protection", null, (_, _) =>
        {
            if (SelectedZip() is not { AutoProtected: true } zip) return;
            try
            {
                _backup.ReleaseProtection(zip.Path);
                LoadList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex.Message, "Could not remove protection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        });
        _backupMenu.Items.Add(new ToolStripSeparator());
        _backupMenu.Items.Add("Verify SHA-256", null, (_, _) => VerifySelected());
        _backupMenu.Items.Add("Restore entire backup...", null, (_, _) => RestoreSelected());
        var deleteItem = _backupMenu.Items.Add("Delete this backup...", null, (_, _) => DeleteSelected());
        _backupMenu.Opening += (_, e) =>
        {
            if (_tree.SelectedNode?.Tag is not HistoryZip zip)
            {
                e.Cancel = true;
                return;
            }

            noteItem.Text = zip.Note.Length == 0 ? "Add note..." : "Edit note...";
            flagItem.Text = zip.Flagged ? "Unflag backup" : "Flag backup";
            release.Visible = zip.AutoProtected;
            deleteItem.Enabled = !zip.Protected;
        };
        Disposed += (_, _) => { _search?.Cancel(); _backupMenu.Dispose(); _groupMenu.Dispose(); };
        treeHost.Controls.Add(_tree, 0, 1);

        _stats = new SaveStatsPanel();
        _inventory = new InventoryPanel();
        _history = new ItemHistoryPanel(_settings);
        _history.ZipRequested += SelectZipByName;
        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(8, 4)
        };
        var statsTab = new TabPage("Statistics")
        {
            UseVisualStyleBackColor = true,
            Padding = new Padding(4, 8, 0, 0)
        };
        statsTab.Controls.Add(_stats);
        var inventoryTab = new TabPage("Inventory")
        {
            UseVisualStyleBackColor = true,
            Padding = new Padding(4, 8, 0, 0)
        };
        inventoryTab.Controls.Add(_inventory);
        var historyTab = new TabPage("Item history")
        {
            UseVisualStyleBackColor = true,
            Padding = new Padding(4, 8, 0, 0)
        };
        historyTab.Controls.Add(_history);
        _tabs.TabPages.Add(statsTab);
        _tabs.TabPages.Add(inventoryTab);
        _tabs.TabPages.Add(historyTab);
        _tabs.SelectedIndexChanged += (_, _) => QueueMapUpdate();
        _inventory.MapChanged += () => { if (_tabs.SelectedIndex == 1) QueueMapUpdate(); };
        _history.MapChanged += () => { if (_tabs.SelectedIndex == 2) QueueMapUpdate(); };
        var mapOnTop = settings.ManageMapPosition == MapPosition.Top;
        var details = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = _mapOnRight ? Orientation.Vertical : Orientation.Horizontal,
            Size = new Size(900, 650),
            SplitterWidth = 7,
            SplitterDistance = _mapOnRight ? 540 : mapOnTop ? 273 : 370,
            // The filter bar can wrap at high DPI. If the two minimums don't fit,
            // WinForms keeps the old pane bounds and clips the right-hand controls.
            Panel1MinSize = _mapOnRight ? 450 : mapOnTop ? 100 : 160,
            Panel2MinSize = _mapOnRight ? 220 : mapOnTop ? 160 : 100
        };
        (mapOnTop ? details.Panel2 : details.Panel1).Controls.Add(_tabs);
        (mapOnTop ? details.Panel1 : details.Panel2).Controls.Add(_map);
        _split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 8,
            Margin = new Padding(0, 4, 0, 8)
        };
        _split.Panel1.Controls.Add(treeHost);
        _split.Panel2.Controls.Add(details);

        _status = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(1000, 0),
            Text = "Close Icarus first. Choose which prospects and user data to restore from the selected ZIP.",
            Margin = new Padding(0, 0, 0, 8)
        };

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            AutoSize = true
        };
        var close = ActionButton("Close", DialogResult.Cancel);
        _restore = ActionButton("Restore...", DialogResult.None,
            tip: "Choose individual prospects, shared user data or everything in the selected ZIP.");
        _restore.Click += (_, _) => RestoreSelected();
        _deleteSelectedItem = new ToolStripMenuItem("Selected zip only")
        {
            ToolTipText = "Remove the highlighted ZIP after clearing any flag and automatic protection."
        };
        _deleteSelectedItem.Click += (_, _) => DeleteSelected();
        _deleteAllItem = new ToolStripMenuItem("All unprotected history")
        {
            ToolTipText = "Keep flagged and auto-preserved backups. The separate archive stays untouched."
        };
        _deleteAllItem.Click += (_, _) => DeleteAll();
        var deleteMenu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = false
        };
        deleteMenu.Items.AddRange([_deleteSelectedItem, _deleteAllItem]);
        _delete = ActionButton("Delete  ▼", DialogResult.None, 118,
            "Remove unprotected backups from history. Live Icarus saves are unchanged.");
        _delete.ContextMenuStrip = deleteMenu;
        _delete.Click += (_, _) => deleteMenu.Show(_delete, new Point(0, _delete.Height));
        var refresh = ActionButton("Refresh", DialogResult.None);
        refresh.Click += (_, _) =>
        {
            LoadList();
            _history.Reload();
        };
        var openFolder = ActionButton("Open folder", DialogResult.None);
        openFolder.Click += (_, _) => OpenFolder(AppConfig.BackupFolder(_settings));
        buttons.Controls.Add(close);
        buttons.Controls.Add(_restore);
        buttons.Controls.Add(_delete);
        buttons.Controls.Add(refresh);
        buttons.Controls.Add(openFolder);
        var archive = Path.Combine(AppConfig.BackupFolder(settings), BackupService.ArchiveFolderName);
        var openArchive = ActionButton("Open archive", DialogResult.None, 140,
            "Older backups set aside when prospect folders were combined.");
        openArchive.Click += (_, _) => OpenFolder(archive);
        buttons.Controls.Add(openArchive);

        root.Controls.Add(_filters, 0, 0);
        root.Controls.Add(_split, 0, 1);
        root.Controls.Add(_status, 0, 2);
        root.Controls.Add(buttons, 0, 3);
        _filters.Changed += ApplyFilters;
        var backups = new TabPage("Backups");
        backups.Controls.Add(root);
        var lostItems = new TabPage("Lost items");
        _lost = new LossPanel(settings, backup, watcher);
        lostItems.Controls.Add(_lost);
        _pages.TabPages.AddRange([backups, lostItems]);
        Controls.Add(_pages);
        CancelButton = close;
        _pages.SelectedIndexChanged += (_, _) =>
        {
            var inLost = _pages.SelectedTab == lostItems;
            AcceptButton = inLost ? _lost.SearchButton : null;
            CancelButton = inLost ? _lost.BackButton : close;
            if (inLost)
            {
                // Assigning a CancelButton sets DialogResult.Cancel, which would close this form.
                _lost.BackButton.DialogResult = DialogResult.None;
                _lost.ActivateFor(SelectedProspectKey(), _all);
            }
            else
                _lost.CancelReview();
        };
        _lost.BackRequested += () => _pages.SelectedTab = backups;
        _lost.ViewBackupRequested += TrySelectZip;
        _map.ExpandButton.Click += (_, _) => ExpandMap(_map);
        if (_lost.Map is { } lostMap)
            lostMap.ExpandButton.Click += (_, _) => ExpandMap(lostMap);
        _inventory.FindLostRequested += FindLostItems;
        _history.FindLostRequested += FindLostItems;
        Resize += (_, _) => SizeStatus();
        Shown += (_, _) =>
        {
            LayoutSplitter();
            SizeStatus();
            QueueMapUpdate();
        };
        _split.SplitterMoved += (_, _) => SizeStatus();
        FormClosing += (_, _) => RememberBounds();

        LoadList();
        openArchive.Visible = Directory.Exists(archive);
        SizeStatus();
    }

    public void NotifyBackup()
    {
        if (IsDisposed)
        {
            return;
        }

        void Apply()
        {
            if (IsDisposed)
            {
                return;
            }

            LoadList();
            _history.Reload();
        }

        if (!IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(Apply);
            return;
        }

        Apply();
    }

    private void LayoutSplitter()
    {
        var width = _split.Width - _split.SplitterWidth;
        if (width < 80)
        {
            return;
        }

        var panel1Min = Math.Min(_mapOnRight ? 300 : 360, Math.Max(80, width / 3));
        var panel2Min = _mapOnRight ? 685 : Math.Min(500, Math.Max(80, width / 2));
        if (panel1Min + panel2Min > width)
        {
            panel1Min = Math.Max(40, width / 2);
            panel2Min = Math.Max(40, width - panel1Min);
        }

        _split.Panel1MinSize = 25;
        _split.Panel2MinSize = 25;
        var saved = _mapOnRight ? _settings.ManageRightMapSplitter : _settings.ManageSplitter;
        var preferred = saved > 0 ? saved : (int)(width * (_mapOnRight ? 0.37 : 0.55));
        _split.SplitterDistance = Math.Clamp(preferred, panel1Min, width - panel2Min);
        _split.Panel1MinSize = panel1Min;
        _split.Panel2MinSize = panel2Min;
    }

    private void ApplySavedBounds()
    {
        if (_settings.ManageWidth <= 0 || _settings.ManageHeight <= 0)
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(Math.Min(1500, area.Width), Math.Min(880, area.Height));
        }
        else
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(
                Math.Clamp(_settings.ManageWidth, MinimumSize.Width, Math.Max(MinimumSize.Width, area.Width)),
                Math.Clamp(_settings.ManageHeight, MinimumSize.Height, Math.Max(MinimumSize.Height, area.Height)));
        }

        if (_settings.ManageMaximized)
        {
            WindowState = FormWindowState.Maximized;
        }
    }

    private void RememberBounds()
    {
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        _settings.ManageWidth = bounds.Width;
        _settings.ManageHeight = bounds.Height;
        _settings.ManageMaximized = WindowState == FormWindowState.Maximized;
        if (_split.Width > _split.SplitterWidth)
        {
            if (_mapOnRight)
            {
                _settings.ManageRightMapSplitter = _split.SplitterDistance;
            }
            else
            {
                _settings.ManageSplitter = _split.SplitterDistance;
            }
        }

        AppConfig.Save(_settings);
    }

    private void SizeStatus()
    {
        _status.MaximumSize = new Size(Math.Max(400, ClientSize.Width - 40), 0);
    }

    private void LoadList()
    {
        _all = _backup.ListHistory().ToList();
        ApplyFilters();
    }

    private async void ApplyFilters()
    {
        _search?.Cancel();
        _search = null;
        var zips = _all.Where(_filters.Matches).ToList();
        var item = _filters.Item;
        if (item.Length > 0 && zips.Count > 0)
        {
            using var search = new CancellationTokenSource();
            _search = search;
            _status.Text = $"Checking {zips.Count} inventories…";
            _tree.Enabled = _restore.Enabled = _delete.Enabled = false;
            try
            {
                var matches = await Task.Run(() => BackupFilters.WithItem(zips, item, search.Token));
                if (search.IsCancellationRequested) return;
                zips = matches;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (search.IsCancellationRequested) return;
                ShowResults([]);
                _status.Text = $"Inventory search failed: {ex.Message}";
                return;
            }
            finally
            {
                if (_search == search) _search = null;
            }
        }
        ShowResults(zips);
    }

    private void ShowResults(List<HistoryZip> zips)
    {
        _tree.Enabled = true;
        _map.ShowSource(null);
        _backupMenu.Close();
        _groupMenu.Close();
        var selectedPath = SelectedZip()?.Path;
        var selectedFile = SelectedGroup()?.Files[0];
        var expanded = _tree.Nodes.Cast<TreeNode>().Where(n => n.IsExpanded)
            .Select(n => ((HistoryZip)n.Tag!).Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _tree.BeginUpdate();
        _syncingFlags = true;
        try
        {
            _tree.Nodes.Clear();
            TreeNode? toSelect = null;
            foreach (var zip in zips)
            {
                var root = new TreeNode(BackupText(zip))
                {
                    Tag = zip,
                    ContextMenuStrip = _backupMenu,
                    ForeColor = zip.Dead ? Color.Firebrick : _tree.ForeColor,
                    ToolTipText = BackupDescription(zip)
                };
                var selected = zip.Path.Equals(selectedPath, StringComparison.OrdinalIgnoreCase);
                if (selected) toSelect = root;
                foreach (var group in zip.Stats.Groups)
                {
                    var child = new TreeNode(group.Label)
                    {
                        Tag = group, ContextMenuStrip = _groupMenu,
                        ToolTipText = string.Join(Environment.NewLine, group.Files)
                    };
                    root.Nodes.Add(child);
                    if (selected && group.Files[0].Equals(selectedFile, StringComparison.OrdinalIgnoreCase))
                        toSelect = child;
                }
                _tree.Nodes.Add(root);
                if (expanded.Contains(zip.Path)) root.Expand();
            }

            _tree.SelectedNode = toSelect ?? _tree.Nodes.Cast<TreeNode>().FirstOrDefault();
            _tree.SelectedNode?.EnsureVisible();

            var flaggedCount = zips.Count(zip => zip.Flagged);
            var restoredCount = zips.Count(zip => zip.Restored);
            if (_filters.Active)
            {
                _status.Text = $"{zips.Count} of {_all.Count} backups match. Clear filters to enable bulk deletion.";
            }
            else if (zips.Count > 0)
            {
                _status.Text =
                    $"{zips.Count} backups" +
                    (flaggedCount > 0 ? $", {flaggedCount} flagged" : "") +
                    (restoredCount > 0 ? $", {restoredCount} restored" : "") +
                    $", {zips.Count(zip => zip.AutoProtected)} auto-preserved. Close Icarus before restoring.";
            }
            else
            {
                _status.Text = "No history zips yet. Use Backup now or wait for a game save.";
            }
        }
        finally
        {
            _syncingFlags = false;
            _tree.EndUpdate();
        }

        UpdateButtons();
        ShowSelectedStats();
        SizeStatus();
    }

    private void OnDrawNode(object? sender, DrawTreeNodeEventArgs e)
    {
        if (e.Node?.Tag is not HistoryZip zip)
        {
            e.DrawDefault = true;
            return;
        }

        var selected = (e.State & TreeNodeStates.Selected) != 0;
        var fg = selected
            ? SystemColors.HighlightText
            : zip.Dead ? Color.Firebrick : _tree.ForeColor;
        var bg = selected ? SystemColors.Highlight : _tree.BackColor;
        using var back = new SolidBrush(bg);
        e.Graphics.FillRectangle(back, e.Bounds);

        var date = DisplayTime(zip);
        var dateWidth = MeasureWidth(date);
        var dateBounds = new Rectangle(e.Bounds.X + 2, e.Bounds.Y, dateWidth, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, date, _tree.Font, dateBounds, fg, TextFlags);

        var box = FlagBoxFromBounds(e.Bounds, dateWidth);
        ControlPaint.DrawCheckBox(e.Graphics, box, zip.Flagged ? ButtonState.Checked : ButtonState.Normal);

        // Reserve the same space on every row, even when the backup has no note.
        var note = NoteBounds(box, e.Bounds);
        if (zip.FullNote.Length > 0)
        {
            DrawNoteBubble(e.Graphics, note);
        }

        var data = SaveDataText(zip);
        var dataX = note.Right + _tree.LogicalToDeviceUnits(4);
        var dataWidth = MeasureWidth(data);
        TextRenderer.DrawText(
            e.Graphics,
            data,
            _tree.Font,
            new Rectangle(dataX, e.Bounds.Y, dataWidth, e.Bounds.Height),
            fg,
            TextFlags);

        var restored = zip.Restored ? "restored" : "";
        if (restored.Length > 0)
        {
            var restoredColor = selected ? fg : Color.FromArgb(46, 125, 50);
            TextRenderer.DrawText(
                e.Graphics,
                restored,
                _tree.Font,
                new Rectangle(dataX + dataWidth + 16, e.Bounds.Y, MeasureWidth(restored), e.Bounds.Height),
                restoredColor,
                TextFlags);
        }

        if ((e.State & TreeNodeStates.Focused) != 0)
        {
            ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds);
        }
    }

    private void OnTreeMouseDown(object? sender, MouseEventArgs e)
    {
        var node = _tree.GetNodeAt(e.Location);
        if (node == null) return;
        if (e.Button == MouseButtons.Right)
            _tree.SelectedNode = node;
        else if (e.Button == MouseButtons.Left && node.Tag is HistoryZip zip && IsFlagHit(node, zip, e.Location))
        {
            _tree.SelectedNode = node;
            ToggleFlag(zip);
        }
    }

    private void ShowNote(HistoryZip zip)
    {
        var edit = new TaskDialogButton("Edit note…");
        var close = TaskDialogButton.Close;
        var page = new TaskDialogPage
        {
            Caption = "Backup note",
            Heading = $"{zip.Prospect}  ·  {DisplayTime(zip)}",
            Text = zip.FullNote,
            Buttons = { edit, close },
            DefaultButton = close,
            AllowCancel = true
        };
        if (TaskDialog.ShowDialog(this, page) == edit)
        {
            EditNote(zip);
        }
    }

    private void EditNote(HistoryZip zip)
    {
        using var dialog = new BackupNoteForm(zip);
        while (dialog.ShowDialog(this) == DialogResult.OK)
        {
            try
            {
                _backup.SetNote(zip.Path, dialog.Note);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show(this, ex.Message, "Could not save note", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                continue;
            }

            // A new autosave can rebuild the tree while the note dialog is open.
            var index = _all.FindIndex(z => z.Path.Equals(zip.Path, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                _all[index] = _all[index] with { Note = dialog.Note };
                ApplyFilters();
            }
            return;
        }
    }

    private void ToggleFlag(HistoryZip zip)
    {
        if (_syncingFlags)
        {
            return;
        }

        var flagged = !zip.Flagged;
        if (!_backup.SetFlagged(zip.Path, flagged))
        {
            return;
        }

        var updated = zip with { Flagged = flagged };
        var index = _all.IndexOf(zip);
        if (index >= 0) _all[index] = updated;
        ApplyFilters();
    }

    private bool IsFlagHit(TreeNode node, HistoryZip zip, Point location)
    {
        var box = FlagBoxFromBounds(node.Bounds, MeasureWidth(DisplayTime(zip)));
        box.Inflate(4, 4);
        return box.Contains(location);
    }

    private bool IsNoteHit(TreeNode node, HistoryZip zip, Point location)
    {
        if (zip.FullNote.Length == 0) return false;
        var bounds = node.Bounds;
        var box = FlagBoxFromBounds(bounds, MeasureWidth(DisplayTime(zip)));
        return NoteBounds(box, bounds).Contains(location);
    }

    private Rectangle NoteBounds(Rectangle box, Rectangle row) =>
        new(box.Right + _tree.LogicalToDeviceUnits(5), row.Top, _tree.LogicalToDeviceUnits(20), row.Height);

    private static void DrawNoteBubble(Graphics graphics, Rectangle bounds)
    {
        var size = Math.Min(bounds.Width - 2, bounds.Height - 1);
        if (size < 1) return;
        var state = graphics.Save();
        graphics.TranslateTransform(bounds.X + (bounds.Width - size) / 2f, bounds.Y + (bounds.Height - size) / 2f);
        graphics.ScaleTransform(size / 16f, size / 16f);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var bubble = new GraphicsPath();
        bubble.AddArc(1, 1, 4, 4, 180, 90);
        bubble.AddArc(11, 1, 4, 4, 270, 90);
        bubble.AddArc(11, 8, 4, 4, 0, 90);
        bubble.AddLine(8, 12, 4, 15);
        bubble.AddLine(4, 15, 4, 12);
        bubble.AddArc(1, 8, 4, 4, 90, 90);
        bubble.CloseFigure();
        using var fill = new SolidBrush(Color.FromArgb(255, 216, 75));
        using var ink = new SolidBrush(Color.FromArgb(102, 73, 8));
        using var outline = new Pen(ink);
        graphics.FillPath(fill, bubble);
        graphics.DrawPath(outline, bubble);
        for (var x = 4; x <= 10; x += 3)
        {
            graphics.FillEllipse(ink, x, 5.5f, 2, 2);
        }
        graphics.Restore(state);
    }

    private int MeasureWidth(string text) =>
        TextRenderer.MeasureText(text, _tree.Font, Size.Empty, TextFormatFlags.NoPadding).Width;

    private static Rectangle FlagBoxFromBounds(Rectangle bounds, int dateWidth)
    {
        var x = bounds.X + 2 + dateWidth + 8;
        var y = bounds.Y + Math.Max(0, (bounds.Height - FlagBoxSize) / 2);
        return new Rectangle(x, y, FlagBoxSize, FlagBoxSize);
    }


    private void ShowSelectedStats()
    {
        QueueMapUpdate();
        var zip = SelectedZip();
        if (zip is null)
        {
            _stats.ShowEmpty();
            _inventory.ShowEmpty();
            return;
        }

        var group = SelectedGroup();
        _stats.ShowStats(zip.Stats, group);
        _inventory.ShowForZip(zip.Path, zip.Name, group);
    }

    // ListView fires deselection and selection separately. Only load the final snapshot.
    private void QueueMapUpdate()
    {
        if (_mapUpdateQueued || !IsHandleCreated || Disposing || IsDisposed) return;
        _mapUpdateQueued = true;
        BeginInvoke(() =>
        {
            _mapUpdateQueued = false;
            if (!IsDisposed && !Disposing) UpdateMap();
        });
    }

    private void UpdateMap()
    {
        if (_tabs.SelectedIndex == 2 && _history.SelectedChange is { } change)
        {
            var lost = change.Action == "lost";
            var time = lost ? change.From : change.At;
            var matches = _all
                .Where(z => z.Time == time && (lost || z.Name.Equals(change.Zip, StringComparison.OrdinalIgnoreCase)))
                .Take(2).ToList();
            // A rotated or ambiguous snapshot can still have a recorded grid, but no reliable actors.
            _map.ShowSource(new MapSource(change.Prospect, matches.Count == 1 ? matches[0].Path : null),
                lost ? change.FromPlace : change.ToPlace, change.Name);
            return;
        }

        var zip = SelectedZip();
        var item = _tabs.SelectedIndex == 1 ? _inventory.SelectedItem : null;
        var prospect = _tabs.SelectedIndex switch
        {
            1 when zip != null => string.IsNullOrWhiteSpace(item?.Prospect) ? _inventory.MapProspect : item.Prospect,
            2 => _history.MapProspect,
            _ => null
        } ?? SelectedProspectKey();
        MapSource? source = string.IsNullOrWhiteSpace(prospect) ? null :
            zip != null ? new MapSource(prospect, zip.Path) :
            new MapSource(prospect, WatchFolder: AppConfig.WatchFolder(_settings));
        _map.ShowSource(source, item?.Source, item?.Name, item?.Site);
    }

    private void SelectZipByName(string zipName)
    {
        if (string.IsNullOrWhiteSpace(zipName))
        {
            return;
        }

        if (!TrySelectZip(zipName))
            _status.Text = $"{zipName} is no longer in the backup list. Its changes are still in item history.";
    }

    private bool TrySelectZip(string zipName)
    {
        if (_filters.Active) _filters.ClearFilters();
        if (!_tree.Enabled) return false;
        foreach (TreeNode root in _tree.Nodes)
        {
            if (root.Tag is HistoryZip zip &&
                (zip.Name.Equals(zipName, StringComparison.OrdinalIgnoreCase) ||
                 zip.Path.Equals(zipName, StringComparison.OrdinalIgnoreCase)))
            {
                _pages.SelectedIndex = 0;
                _tabs.SelectedIndex = 0;
                _tree.SelectedNode = root;
                root.EnsureVisible();
                return true;
            }
        }
        return false;
    }

    private void UpdateButtons()
    {
        var root = _tree.SelectedNode?.Tag as HistoryZip;
        _restore.Enabled = SelectedZip()?.Stats.Groups.Count > 0;
        _restore.Text = SelectedGroup() == null ? "Restore all..." : "Restore...";
        _delete.Enabled = root != null;
        _deleteSelectedItem.Enabled = root is { Protected: false };
        _deleteAllItem.Enabled = !_filters.Active && CountUnprotected() > 0;
    }

    private int CountUnprotected() => _all.Count(zip => !zip.Protected);

    private HistoryZip? SelectedZip() =>
        (_tree.SelectedNode?.Parent ?? _tree.SelectedNode)?.Tag as HistoryZip;

    private RestoreGroup? SelectedGroup() => _tree.SelectedNode?.Tag as RestoreGroup;

    private string? SelectedProspectKey() =>
        SelectedGroup() is { } group ? group.Prospect : SelectedZip()?.Stats.ProspectId;

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space && _tree.SelectedNode?.Tag is HistoryZip zip)
        {
            ToggleFlag(zip);
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.Enter && _restore.Enabled)
        {
            e.SuppressKeyPress = true;
            RestoreSelected();
        }
        else if (e.KeyCode == Keys.Delete && _tree.SelectedNode?.Tag is HistoryZip)
        {
            DeleteSelected();
            e.Handled = true;
        }
    }

    private void ExpandMap(TacticalMapPanel map)
    {
        if (_pages.SelectedTab is not { } page || map.ExpandedView() is not { } view) return;
        var content = page.Controls[0];
        var accept = AcceptButton;
        var cancel = CancelButton;
        content.Hide();
        page.Controls.Add(view);
        AcceptButton = null;
        CancelButton = view.ExpandButton;
        view.ExpandButton.DialogResult = DialogResult.None;
        view.ExpandButton.Click += Return;
        _pages.Deselecting += Return;
        view.Select();

        void Return(object? sender, EventArgs e)
        {
            _pages.Deselecting -= Return;
            AcceptButton = accept;
            CancelButton = cancel;
            if (cancel == _lost.BackButton) _lost.BackButton.DialogResult = DialogResult.None;
            map.ApplyView(view);
            view.Dispose();
            content.Show();
            map.ExpandButton.Focus();
        }
    }

    private void FindLostItems(string name, string kind, string prospect)
    {
        _pages.SelectedIndex = 1;
        _lost.FindItem(name, kind, string.IsNullOrWhiteSpace(prospect) ? SelectedProspectKey() : prospect);
    }

    private void VerifySelected()
    {
        if (SelectedZip() is not { } zip) return;
        string report;
        try
        {
            UseWaitCursor = true;
            report = BackupHashes.VerifyZip(zip.Path, SelectedGroup());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            MessageBox.Show(this, ex.Message, "Backup verification failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        finally { UseWaitCursor = false; }
        MessageBox.Show(this, report, "Backup verified", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void RestoreSelected()
    {
        var zip = SelectedZip();
        if (zip is null)
        {
            return;
        }

        if (GameProcess.IsIcarusRunning())
        {
            MessageBox.Show(
                this,
                "Icarus is running. Close the game, then restore.",
                WindowTitle,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (zip.Stats.Groups.Count == 0)
        {
            MessageBox.Show(this, "This backup has no readable save files.", WindowTitle,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        using var options = new RestoreOptionsForm(zip, SelectedGroup());
        if (options.ShowDialog(this) != DialogResult.OK) return;
        var selected = options.SelectedGroups;
        if (selected.Count == 0) return;

        var watch = AppConfig.WatchFolder(_settings);
        var deadNote = zip.Dead ? "This backup has a dead character.\n\n" : "";
        var shared = selected.Any(group => group.IsUserData)
            ? "Shared user data will be restored. This can affect characters and their links to other worlds."
            : "Shared user data will stay unchanged.";
        var names = string.Join("\n", selected.Select(group => $"• {group.Label}"));
        var count = selected.Sum(group => group.Files.Count);
        var confirm = MessageBox.Show(
            this,
            deadNote +
            $"Restore {(count == 1 ? "1 file" : $"{count} files")} from this backup?\n{BackupDescription(zip)}\n\n" +
            $"{names}\n\n{shared}\nUnselected prospects will stay unchanged.\n\n" +
            "The app will verify SHA-256 hashes for the selection and stop if verification fails.\n\n" +
            $"Before replacing files, the app will copy your current saves into\n{Path.Combine(watch, BackupService.RestoreSafetyFolderName)}",
            "Confirm restore",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (confirm != DialogResult.Yes)
        {
            return;
        }

        if (GameProcess.IsIcarusRunning())
        {
            MessageBox.Show(
                this,
                "Icarus is still running. Close the game, then restore.",
                WindowTitle,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _restore.Enabled = false;
        UseWaitCursor = true;
        RestoreResult result;
        _watcher.PauseWatching();
        try
        {
            result = _backup.Restore(zip.Path, selected);
        }
        finally
        {
            _watcher.ResumeWatching();
            UseWaitCursor = false;
            UpdateButtons();
        }

        if (result.Success)
        {
            _lost.InvalidateSearch();
            LoadList();
            _status.Text = result.Message;
            MessageBox.Show(this, result.Message, WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else
        {
            _status.Text = result.Message;
            MessageBox.Show(this, result.Message, WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void DeleteSelected()
    {
        var zip = _tree.SelectedNode?.Tag as HistoryZip;
        if (zip is null)
        {
            return;
        }

        if (zip.Protected)
        {
            MessageBox.Show(
                this,
                "Remove any manual flag and automatic protection before deleting this backup.",
                "Delete selected",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var confirm = MessageBox.Show(
            this,
            $"Delete this backup{(zip.FullNote.Length > 0 ? " and its note" : "")} from history?\n\n{BackupDescription(zip)}\n\nOther backups and live Icarus saves are not changed.",
            "Delete selected",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (confirm != DialogResult.Yes)
        {
            return;
        }

        var deleted = 0;
        var failed = 0;
        try
        {
            if (_backup.DeleteHistory(zip.Path))
            {
                deleted++;
            }
            else
            {
                failed++;
            }
        }
        catch (Exception ex)
        {
            failed++;
            AppLog.Warn($"Could not delete {zip.Name}: {ex.Message}");
        }

        LoadList();
        _status.Text = failed == 0
            ? $"Deleted {deleted} history zip(s)."
            : $"Deleted {deleted} history zip(s); {failed} could not be removed.";
    }


    private void DeleteAll()
    {
        if (_filters.Active || _search != null) return;
        var unprotected = CountUnprotected();
        if (unprotected == 0)
        {
            return;
        }

        var confirm = MessageBox.Show(
            this,
            $"Delete all {unprotected} unprotected backups from the shared history?\n\nFlagged and auto-preserved saves are kept.\nLive Icarus saves are unchanged.",
            "Delete all history",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (confirm != DialogResult.Yes)
        {
            return;
        }

        var deleted = _backup.DeleteAllHistory();
        LoadList();
        _status.Text = $"Deleted {deleted} unprotected history zip(s).";
    }

    private static string BackupText(HistoryZip zip)
    {
        var restored = zip.Restored ? "restored" : "";
        return $"{DisplayTime(zip)}                  {SaveDataText(zip)}    {restored}";
    }

    private static string BackupDescription(HistoryZip zip) =>
        zip.FullNote.Length == 0 ? zip.Path : $"Note: {zip.FullNote}\n{zip.Path}";

    private static string SaveDataText(HistoryZip zip)
    {
        var status = zip.Dead ? "Dead" : "Alive";
        return $"{status,-5}    {(zip.AutoProtected ? "★ Auto    " : "")}{FormatSize(zip.Bytes),8}    {zip.Name}";
    }

    private static string DisplayTime(HistoryZip zip) => zip.SavedAt.ToString("yyyy-MM-dd HH:mm:ss");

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

    private static readonly ToolTip ButtonTips = new()
    {
        AutoPopDelay = 12000,
        InitialDelay = 400,
        ReshowDelay = 200,
        ShowAlways = true
    };

    private static Button ActionButton(string text, DialogResult result, int width = 118, string? tip = null)
    {
        var button = new Button
        {
            Text = text,
            DialogResult = result,
            AutoSize = false,
            Size = new Size(width, 34),
            Margin = new Padding(8, 0, 0, 0),
            UseVisualStyleBackColor = true
        };
        if (!string.IsNullOrWhiteSpace(tip))
        {
            ButtonTips.SetToolTip(button, tip);
        }

        return button;
    }

    private void OpenFolder(string path)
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
            MessageBox.Show(this, $"Could not open {path}.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

}
