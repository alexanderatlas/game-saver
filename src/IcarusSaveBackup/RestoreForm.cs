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
    private readonly ContextMenuStrip _backupMenu = new() { ShowImageMargin = false };
    private readonly SplitContainer _split;
    private readonly bool _mapOnRight;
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
    private readonly ToolStripMenuItem _deleteProspectItem;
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
            Padding = new Padding(16, 16, 16, 12)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var header = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 8)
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
            Text = WindowTitle,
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

        var treeHost = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 4, 0, 8)
        };
        treeHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        treeHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        treeHost.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 0, 0, 6),
            Text = "Right-click a backup to add a note, restore or delete it. Check the box after the date to protect a save from rotation and deletion. Restored marks a backup already written back to Icarus."
        }, 0, 0);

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
        _tree.MouseDown += OnTreeMouseDown;
        _tree.AfterSelect += (_, _) =>
        {
            _backupMenu.Close();
            UpdateButtons();
            ShowSelectedStats();
        };
        _tree.NodeMouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.Node?.Tag is HistoryZip zip && !IsFlagHit(e.Node, zip, e.Location))
            {
                RestoreSelected();
            }
        };
        _tree.KeyDown += OnTreeKeyDown;
        var noteItem = _backupMenu.Items.Add("Add note...", null, (_, _) => EditSelectedNote());
        var flagItem = _backupMenu.Items.Add("Flag backup", null, (_, _) =>
        {
            if (_tree.SelectedNode is { Tag: HistoryZip zip } node)
            {
                ToggleFlag(node, zip);
            }
        });
        _backupMenu.Items.Add(new ToolStripSeparator());
        _backupMenu.Items.Add("Restore this backup...", null, (_, _) => RestoreSelected());
        var deleteItem = _backupMenu.Items.Add("Delete this backup...", null, (_, _) => DeleteSelected());
        _backupMenu.Opening += (_, e) =>
        {
            if (SelectedZip() is not { } zip)
            {
                e.Cancel = true;
                return;
            }

            noteItem.Text = zip.Note.Length == 0 ? "Add note..." : "Edit note...";
            flagItem.Text = zip.Flagged ? "Unflag backup" : "Flag backup";
            deleteItem.Enabled = !zip.Flagged;
        };
        Disposed += (_, _) => _backupMenu.Dispose();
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
            Panel1MinSize = _mapOnRight ? 450 : mapOnTop ? 150 : 210,
            Panel2MinSize = _mapOnRight ? 260 : mapOnTop ? 210 : 150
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
            Text = "Close Icarus first. Current live files are copied into the game folder, then the selected zip overwrites them.",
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
        _restore = ActionButton("Restore", DialogResult.None);
        _restore.Click += (_, _) => RestoreSelected();
        _deleteSelectedItem = new ToolStripMenuItem("Selected zip only")
        {
            ToolTipText = "Remove only the highlighted backup zip. Flagged zips cannot be deleted until you uncheck them."
        };
        _deleteSelectedItem.Click += (_, _) => DeleteSelected();
        _deleteProspectItem = new ToolStripMenuItem("All unflagged zips for this prospect")
        {
            ToolTipText = "Remove unflagged history zips for this prospect. Flagged zips stay."
        };
        _deleteProspectItem.Click += (_, _) => DeleteProspect();
        _deleteAllItem = new ToolStripMenuItem("All unflagged history")
        {
            ToolTipText = "Remove unflagged history zips for every prospect. Flagged zips stay."
        };
        _deleteAllItem.Click += (_, _) => DeleteAll();
        var deleteMenu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = false
        };
        deleteMenu.Items.AddRange([_deleteSelectedItem, _deleteProspectItem, _deleteAllItem]);
        _delete = ActionButton("Delete  ▼", DialogResult.None, 118,
            "Choose what to remove from history. Flagged saves are kept. Live Icarus saves are not changed.");
        _delete.ContextMenuStrip = deleteMenu;
        _delete.Click += (_, _) => deleteMenu.Show(_delete, new Point(0, _delete.Height));
        var refresh = ActionButton("Refresh", DialogResult.None);
        refresh.Click += (_, _) =>
        {
            LoadList();
            _history.Reload();
        };
        var lost = ActionButton("Lost items", DialogResult.None, 118,
            "Find lost or owned items across live prospects, backups and item history. Recover lost items from retained backups.");
        lost.Click += (_, _) => ShowLostItems();
        var openFolder = ActionButton("Open folder", DialogResult.None);
        openFolder.Click += (_, _) => OpenFolder(AppConfig.BackupFolder(_settings));
        buttons.Controls.Add(close);
        buttons.Controls.Add(_restore);
        buttons.Controls.Add(_delete);
        buttons.Controls.Add(lost);
        buttons.Controls.Add(refresh);
        buttons.Controls.Add(openFolder);

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(_split, 0, 1);
        root.Controls.Add(_status, 0, 2);
        root.Controls.Add(buttons, 0, 3);
        Controls.Add(root);
        CancelButton = close;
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
        var panel2Min = _mapOnRight ? LogicalToDeviceUnits(720) : Math.Min(500, Math.Max(80, width / 2));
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
        _map.ShowSource(null);
        _backupMenu.Close();
        var selectedPath = SelectedZip()?.Path;
        var selectedProspect = SelectedProspectKey();
        _tree.BeginUpdate();
        _syncingFlags = true;
        try
        {
            _tree.Nodes.Clear();
            var zips = _backup.ListHistory();
            var groups = zips
                .GroupBy(zip => string.IsNullOrWhiteSpace(zip.ProspectKey) ? "unknown" : zip.ProspectKey,
                    StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.First().Prospect, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            TreeNode? toSelect = null;
            foreach (var group in groups)
            {
                var flagged = group.Count(zip => zip.Flagged);
                var display = string.IsNullOrWhiteSpace(group.First().Prospect) ? group.Key : group.First().Prospect;
                var title = flagged > 0
                    ? $"{display}   ({group.Count()} saves, {flagged} flagged)"
                    : $"{display}   ({group.Count()} saves)";
                var prospectNode = new TreeNode(title)
                {
                    Tag = new ProspectNode(group.Key, display),
                    NodeFont = new Font(_tree.Font, FontStyle.Bold)
                };

                foreach (var zip in group.OrderByDescending(item => item.Time))
                {
                    var leaf = new TreeNode(LeafText(zip))
                    {
                        Tag = zip,
                        ContextMenuStrip = _backupMenu,
                        ForeColor = zip.Dead ? Color.Firebrick : _tree.ForeColor,
                        ToolTipText = BackupDescription(zip)
                    };
                    prospectNode.Nodes.Add(leaf);
                    if (selectedPath is not null &&
                        string.Equals(zip.Path, selectedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        toSelect = leaf;
                    }
                }

                prospectNode.Expand();
                _tree.Nodes.Add(prospectNode);
                if (toSelect is null &&
                    selectedProspect is not null &&
                    string.Equals(group.Key, selectedProspect, StringComparison.OrdinalIgnoreCase))
                {
                    toSelect = prospectNode;
                }
            }

            if (toSelect is not null)
            {
                _tree.SelectedNode = toSelect;
            }
            else if (_tree.Nodes.Count > 0 && _tree.Nodes[0].Nodes.Count > 0)
            {
                _tree.SelectedNode = _tree.Nodes[0].Nodes[0];
            }

            var flaggedCount = zips.Count(zip => zip.Flagged);
            var restoredCount = zips.Count(zip => zip.Restored);
            if (zips.Count > 0)
            {
                _status.Text =
                    $"Close Icarus first. {zips.Count} history zip(s)" +
                    (flaggedCount > 0 ? $", {flaggedCount} flagged" : "") +
                    (restoredCount > 0 ? $", {restoredCount} restored" : "") +
                    $". Check the box after the date to keep a save through rotation and bulk delete. Current live files are copied into {BackupService.RestoreSafetyFolderName} in the game folder, then the zip overwrites them.";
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

        var data = SaveDataText(zip);
        var dataX = box.Right + 8;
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
        if (node?.Tag is not HistoryZip zip)
        {
            return;
        }

        if (e.Button == MouseButtons.Right)
        {
            _tree.SelectedNode = node;
        }
        else if (e.Button == MouseButtons.Left && IsFlagHit(node, zip, e.Location))
        {
            _tree.SelectedNode = node;
            ToggleFlag(node, zip);
        }
    }

    private void EditSelectedNote()
    {
        if (SelectedZip() is not { } zip)
        {
            return;
        }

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
            if (_tree.SelectedNode is { Tag: HistoryZip current } node &&
                string.Equals(current.Path, zip.Path, StringComparison.OrdinalIgnoreCase))
            {
                var updated = current with { Note = dialog.Note };
                node.Tag = updated;
                node.Text = LeafText(updated);
                node.ToolTipText = BackupDescription(updated);
                _tree.Invalidate();
            }
            return;
        }
    }

    private void ToggleFlag(TreeNode node, HistoryZip zip)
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
        node.Tag = updated;
        node.Text = LeafText(updated);
        if (node.Parent is { Tag: ProspectNode } parent)
        {
            RefreshProspectTitle(parent);
        }

        _tree.Invalidate(node.Bounds);
        UpdateButtons();
    }

    private bool IsFlagHit(TreeNode node, HistoryZip zip, Point location)
    {
        var box = FlagBoxFromBounds(node.Bounds, MeasureWidth(DisplayTime(zip)));
        box.Inflate(4, 4);
        return box.Contains(location);
    }

    private int MeasureWidth(string text) =>
        TextRenderer.MeasureText(text, _tree.Font, Size.Empty, TextFormatFlags.NoPadding).Width;

    private static Rectangle FlagBoxFromBounds(Rectangle bounds, int dateWidth)
    {
        var x = bounds.X + 2 + dateWidth + 8;
        var y = bounds.Y + Math.Max(0, (bounds.Height - FlagBoxSize) / 2);
        return new Rectangle(x, y, FlagBoxSize, FlagBoxSize);
    }

    private void RefreshProspectTitle(TreeNode prospectNode)
    {
        if (prospectNode.Tag is not ProspectNode prospect)
        {
            return;
        }

        var zips = prospectNode.Nodes.Cast<TreeNode>().Select(node => node.Tag).OfType<HistoryZip>().ToList();
        var flagged = zips.Count(zip => zip.Flagged);
        prospectNode.Text = flagged > 0
            ? $"{prospect.Display}   ({zips.Count} saves, {flagged} flagged)"
            : $"{prospect.Display}   ({zips.Count} saves)";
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

        _stats.ShowStats(zip.Stats, zip.Path);
        _inventory.ShowForZip(zip.Path, zip.Name);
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
            var matches = _tree.Nodes.Cast<TreeNode>().SelectMany(node => node.Nodes.Cast<TreeNode>())
                .Select(node => node.Tag).OfType<HistoryZip>()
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

        foreach (TreeNode prospect in _tree.Nodes)
        {
            foreach (TreeNode leaf in prospect.Nodes)
            {
                if (leaf.Tag is HistoryZip zip &&
                    (string.Equals(zip.Name, zipName, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(Path.GetFileName(zip.Path), zipName, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(zip.Path, zipName, StringComparison.OrdinalIgnoreCase)))
                {
                    _tree.SelectedNode = leaf;
                    leaf.EnsureVisible();
                    if (_tabs.TabPages.Count > 0)
                    {
                        _tabs.SelectedIndex = 0;
                    }

                    return;
                }
            }
        }

        MessageBox.Show(
            this,
            zipName + " is no longer in the zip list. The change is still in item history. Zip rotation may have removed that backup.",
            Text,
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void UpdateButtons()
    {
        var hasItems = _tree.Nodes.Count > 0;
        var zip = SelectedZip();
        var prospect = SelectedProspectKey();
        var unflagged = CountUnflagged();
        _restore.Enabled = zip is not null;
        _delete.Enabled = hasItems;
        _deleteSelectedItem.Enabled = zip is { Flagged: false };
        _deleteProspectItem.Enabled = prospect is not null;
        _deleteAllItem.Enabled = unflagged > 0;
    }

    private int CountUnflagged() =>
        _tree.Nodes.Cast<TreeNode>()
            .SelectMany(node => node.Nodes.Cast<TreeNode>())
            .Select(node => node.Tag)
            .OfType<HistoryZip>()
            .Count(zip => !zip.Flagged);

    private HistoryZip? SelectedZip() => _tree.SelectedNode?.Tag as HistoryZip;

    private string? SelectedProspectKey() =>
        _tree.SelectedNode?.Tag switch
        {
            HistoryZip zip => zip.ProspectKey,
            ProspectNode prospect => prospect.Key,
            _ => null
        };

    private string? SelectedProspectDisplay() =>
        _tree.SelectedNode?.Tag switch
        {
            HistoryZip zip => string.IsNullOrWhiteSpace(zip.Prospect) ? zip.ProspectKey : zip.Prospect,
            ProspectNode prospect => prospect.Display,
            _ => null
        };

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space && _tree.SelectedNode?.Tag is HistoryZip zip)
        {
            ToggleFlag(_tree.SelectedNode, zip);
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.Delete)
        {
            DeleteSelected();
            e.Handled = true;
        }
    }

    private void ShowLostItems()
    {
        using var form = new LossForm(_settings, _backup, _watcher, SelectedProspectKey());
        form.ShowDialog(this);
        LoadList();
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

        var watch = AppConfig.WatchFolder(_settings);
        var deadNote = zip.Dead ? "This backup has a dead character.\n\n" : "";
        var confirm = MessageBox.Show(
            this,
            deadNote +
            "Close Icarus before restoring.\n\n" +
            "This will:\n" +
            $"1. Copy your current live saves into:\n   {Path.Combine(watch, BackupService.RestoreSafetyFolderName)}\n" +
            $"2. Overwrite live files from this backup:\n{BackupDescription(zip)}\n\n" +
            "Continue?",
            WindowTitle,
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
            result = _backup.Restore(zip.Path);
        }
        finally
        {
            _watcher.ResumeWatching();
            UseWaitCursor = false;
            UpdateButtons();
        }

        if (result.Success)
        {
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
        var zip = SelectedZip();
        if (zip is null)
        {
            return;
        }

        if (zip.Flagged)
        {
            MessageBox.Show(
                this,
                "This backup is flagged. Uncheck it first if you want to delete it.",
                "Delete selected",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var confirm = MessageBox.Show(
            this,
            $"Delete this backup{(zip.Note.Length > 0 ? " and its note" : "")} from history?\n\n{BackupDescription(zip)}\n\nOther backups and live Icarus saves are not changed.",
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

    private void DeleteProspect()
    {
        var key = SelectedProspectKey();
        var display = SelectedProspectDisplay();
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        var confirm = MessageBox.Show(
            this,
            $"Delete every unflagged history zip for this prospect:\n\n{display}\n\nFlagged saves for this prospect are kept.\nLive Icarus saves are not changed.",
            "Delete this prospect",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (confirm != DialogResult.Yes)
        {
            return;
        }

        var deleted = _backup.DeleteHistoryForProspect(key);
        LoadList();
        _status.Text = $"Deleted {deleted} unflagged history zip(s) for {display}.";
    }

    private void DeleteAll()
    {
        var unflagged = CountUnflagged();
        if (unflagged == 0)
        {
            return;
        }

        var confirm = MessageBox.Show(
            this,
            $"Delete all {unflagged} unflagged history zips for every prospect?\n\nFlagged saves are kept.\nLive Icarus saves are not changed.",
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
        _status.Text = $"Deleted {deleted} unflagged history zip(s).";
    }

    private static string LeafText(HistoryZip zip)
    {
        var restored = zip.Restored ? "restored" : "";
        return $"{DisplayTime(zip)}          {SaveDataText(zip)}    {restored}";
    }

    private static string BackupDescription(HistoryZip zip) =>
        zip.Note.Length == 0 ? zip.Path : $"{zip.Path}\nNote: {zip.Note}";

    private static string SaveDataText(HistoryZip zip)
    {
        var status = zip.Dead ? "Dead" : "Alive";
        var note = zip.Note.Length > 36 ? zip.Note[..35] + "…" : zip.Note;
        var label = note.Length == 0 ? zip.Name : $"{note}    ·    {zip.Name}";
        return $"{status,-5}    {FormatSize(zip.Bytes),8}    {label}";
    }

    private static string DisplayTime(HistoryZip zip)
    {
        var stem = Path.GetFileNameWithoutExtension(zip.Name);
        var parts = stem.Split('_');
        if (parts.Length >= 3 &&
            DateTime.TryParseExact(parts[1] + parts[2], "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.None, out var stamp))
        {
            return stamp.ToString("yyyy-MM-dd HH:mm:ss");
        }

        return zip.Time.ToString("yyyy-MM-dd HH:mm:ss");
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

    private sealed record ProspectNode(string Key, string Display);
}
