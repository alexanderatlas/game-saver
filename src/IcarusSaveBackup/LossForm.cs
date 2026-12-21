namespace IcarusSaveBackup;

public sealed class LossForm : Form
{
    private const string AllProspects = "All prospects";

    private readonly BackupService _backup;
    private readonly SaveWatcher _watcher;
    private readonly AppSettings _settings;
    private readonly ComboBox _prospect;
    private readonly TextBox _itemName;
    private readonly ComboBox _availability;
    private readonly CheckBox _includeHistory;
    private readonly Dictionary<string, ToolStripMenuItem> _kindBoxes = new(StringComparer.Ordinal);
    private readonly Button _categories;
    private readonly CheckBox _player;
    private readonly CheckBox _mount;
    private readonly CheckBox _base;
    private readonly Button _search;
    private readonly Label _summary;
    private readonly TacticalMapPanel? _map;
    private readonly ListView _targets;
    private readonly Label _targetTitle;
    private readonly Label _targetMessage;
    private readonly TextBox _targetFilter;
    private readonly ListView _list;
    private readonly Label _status;
    private readonly Button _restoreLive;
    private IReadOnlyList<ItemLoss> _losses = [];
    private int _load;
    private int _targetLoad;
    private string? _listedProspect;
    private IReadOnlyList<InsertTargetChoice> _choices = [];
    private bool _updatingResults;
    private bool _selectionQueued;
    private bool _sizing;

    public LossForm(
        AppSettings settings,
        BackupService backup,
        SaveWatcher watcher,
        string? startProspect)
    {
        _settings = settings;
        _backup = backup;
        _watcher = watcher;
        AppConfig.Normalize(_settings);

        Text = "Lost items";
        Icon = AppIcon.Current;
        ShowIcon = true;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        MinimumSize = new Size(940, 600);
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(1460, area.Width), Math.Min(820, area.Height));

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = settings.ShowLossMap ? 2 : 1,
            RowCount = 7,
            Padding = new Padding(16, 16, 16, 12)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, settings.ShowLossMap ? 70 : 100));
        if (settings.ShowLossMap)
        {
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        }
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var searchRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 2,
            AutoSize = true,
            Margin = Padding.Empty
        };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchRow.Controls.Add(Heading("Item"), 0, 0);
        searchRow.Controls.Add(Heading("Prospect"), 1, 0);
        searchRow.Controls.Add(Heading("Status"), 2, 0);
        _prospect = new ComboBox
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(0, 0, 8, 0)
        };
        _prospect.Items.Add(AllProspects);
        if (!string.IsNullOrWhiteSpace(startProspect))
        {
            _prospect.Items.Add(startProspect);
        }
        _prospect.SelectedIndex = _prospect.Items.Count - 1;
        _prospect.SelectedIndexChanged += ProspectChanged;
        _itemName = new TextBox
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            PlaceholderText = "Search by name or item ID",
            Margin = new Padding(0, 0, 8, 0)
        };
        _availability = new ComboBox
        {
            Anchor = AnchorStyles.Left,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 146,
            Margin = new Padding(0, 0, 8, 0)
        };
        _availability.Items.AddRange(["Lost only", "Still owned", "All items"]);
        _availability.SelectedIndex = 0;
        var filterHeight = Math.Max(_itemName.PreferredHeight, _availability.PreferredHeight);
        _search = new Button
        {
            Text = "Search",
            Anchor = AnchorStyles.Right,
            Size = new Size(118, filterHeight),
            Margin = Padding.Empty
        };
        _search.Click += (_, _) => Scan();
        searchRow.Controls.Add(_itemName, 0, 1);
        searchRow.Controls.Add(_prospect, 1, 1);
        searchRow.Controls.Add(_availability, 2, 1);
        searchRow.Controls.Add(_search, 3, 1);
        root.Controls.Add(searchRow, 0, 0);

        var filters = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 6, 0, 10)
        };
        _categories = new Button
        {
            Anchor = AnchorStyles.None,
            Size = new Size(244, filterHeight),
            Margin = new Padding(0, 0, 20, 0)
        };
        ConfigureCategories();
        filters.Controls.Add(_categories);
        var lookIn = Heading("Look in");
        lookIn.Anchor = AnchorStyles.None;
        lookIn.Margin = new Padding(0, 0, 12, 0);
        filters.Controls.Add(lookIn);
        _player = AddBox(filters, "Player", _settings.LossPlayer is not false);
        _mount = AddBox(filters, "Mount", _settings.LossMount is not false);
        _base = AddBox(filters, "Base", _settings.LossBase is not false);
        _includeHistory = AddBox(filters, "Include 3-year history", false);
        root.Controls.Add(filters, 0, 1);
        _search.EnabledChanged += (_, _) =>
            filters.Enabled = _itemName.Enabled = _availability.Enabled = _prospect.Enabled = _search.Enabled;

        _summary = Heading("Results");
        root.Controls.Add(_summary, 0, 2);

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.FixedSingle,
            Scrollable = true,
            MultiSelect = true,
            ShowItemToolTips = true,
            Margin = Padding.Empty
        };
        ItemIcons.Bind(_list);
        _list.Columns.Add("Item", 180);
        _list.Columns.Add("Status", 72);
        _list.Columns.Add("Qty", 50);
        _list.Columns.Add("Category", 90);
        _list.Columns.Add("Location", 180);
        _list.Columns.Add("Prospect", 140);
        _list.Columns.Add("Last seen", 140);
        _list.Columns.Add("Backup", 100);
        root.Controls.Add(_list, 0, 3);

        var targetRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            AutoSize = true,
            Margin = new Padding(0, 12, 0, 6)
        };
        targetRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        targetRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _targetTitle = Heading("Insert into");
        targetRow.Controls.Add(_targetTitle, 0, 0);
        _targetFilter = new TextBox
        {
            Width = 250, PlaceholderText = "Filter destinations", Enabled = false, Margin = Padding.Empty
        };
        targetRow.Controls.Add(_targetFilter, 1, 0);
        root.Controls.Add(targetRow, 0, 4);

        var targetPanel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        _targets = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.FixedSingle,
            MultiSelect = false,
            ShowItemToolTips = true,
            Visible = false
        };
        _targets.Columns.Add("Destination", 280);
        _targets.Columns.Add("Used / capacity", 120);
        _targets.Columns.Add("Free slots", 90);
        _targets.Columns.Add("Status", 90);
        _targets.SelectedIndexChanged += (_, _) => UpdateButtons();
        _targets.Resize += (_, _) => SizeColumns();
        _targetMessage = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            BackColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
            Text = "Select a lost item with a backup to see available containers.",
            Padding = new Padding(10)
        };
        targetPanel.Controls.Add(_targets);
        targetPanel.Controls.Add(_targetMessage);
        root.Controls.Add(targetPanel, 0, 5);

        _status = new Label
        {
            Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty, Text = "Choose filters and press Enter or click Search."
        };

        var buttons = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            Margin = new Padding(0, 10, 0, 0),
            AutoSize = true
        };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var close = new Button
        {
            Text = "Close",
            AutoSize = false,
            Size = new Size(118, 34),
            Margin = new Padding(8, 0, 0, 0),
            DialogResult = DialogResult.Cancel
        };
        _restoreLive = new Button
        {
            Text = "Insert selected",
            AutoSize = false,
            Size = new Size(150, 34),
            Margin = new Padding(8, 0, 0, 0),
            Enabled = false
        };
        _restoreLive.Click += (_, _) => RestoreSelected();
        buttons.Controls.Add(_status, 0, 0);
        buttons.Controls.Add(_restoreLive, 1, 0);
        buttons.Controls.Add(close, 2, 0);
        root.Controls.Add(buttons, 0, 6);
        if (settings.ShowLossMap)
        {
            _map = new TacticalMapPanel { Margin = new Padding(12, 0, 0, 0) };
            root.SetColumnSpan(searchRow, 2);
            root.SetColumnSpan(filters, 2);
            root.SetColumnSpan(buttons, 2);
            root.Controls.Add(_map, 1, 2);
            root.SetRowSpan(_map, 4);
            Shown += (_, _) => ShowMap(null);
        }

        Controls.Add(root);
        CancelButton = close;
        AcceptButton = _search;
        _list.SelectedIndexChanged += ResultSelectionChanged;
        _list.Resize += (_, _) => SizeColumns();
        _list.DoubleClick += (_, _) => OpenLastSeenBackup();
        _targetFilter.TextChanged += (_, _) => ShowTargets();
        _targetFilter.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _targets.Focus();
            }
        };
        SizeColumns();
        _itemName.TextChanged += FiltersChanged;
        _availability.SelectedIndexChanged += FiltersChanged;
        foreach (var box in new[] { _player, _mount, _base, _includeHistory })
        {
            box.CheckedChanged += FiltersChanged;
        }
    }

    private static Label Heading(string text) => new()
    {
        AutoSize = true, Text = text, Font = new Font("Segoe UI", 9f, FontStyle.Bold),
        Margin = new Padding(0, 4, 12, 4)
    };

    private void ConfigureCategories()
    {
        var menu = new ContextMenuStrip();
        _categories.Disposed += (_, _) => menu.Dispose();
        _categories.Click += (_, _) => menu.Show(_categories, 0, _categories.Height);
        menu.Closing += (_, e) => e.Cancel = e.CloseReason == ToolStripDropDownCloseReason.ItemClicked;
        menu.Items.Add("Select all", null, (_, _) => SetCategories(ItemCategory.All));
        menu.Items.Add("Tools and weapons", null, (_, _) => SetCategories(ItemCategory.DefaultLossCategories));
        menu.Items.Add("Clear selection", null, (_, _) => SetCategories([]));
        menu.Items.Add(new ToolStripSeparator());
        foreach (var category in ItemCategory.All)
        {
            var item = new ToolStripMenuItem(ItemCategory.FilterLabel(category))
            {
                CheckOnClick = true,
                Checked = _settings.LossCategories!.Contains(category, StringComparer.OrdinalIgnoreCase)
            };
            item.CheckedChanged += (_, _) =>
            {
                UpdateCategoryText();
                FiltersChanged(item, EventArgs.Empty);
            };
            _kindBoxes.Add(category, item);
            menu.Items.Add(item);
        }
        UpdateCategoryText();
    }

    private void SetCategories(string[] categories)
    {
        foreach (var (key, item) in _kindBoxes)
        {
            item.Checked = categories.Contains(key);
        }
    }

    private void UpdateCategoryText()
    {
        var selected = SelectedCategories();
        var label = selected.Count switch
        {
            0 => "None selected",
            1 or 2 => string.Join(", ", selected.Select(ItemCategory.FilterLabel)),
            _ when selected.Count == _kindBoxes.Count => "All",
            _ => $"{selected.Count} selected"
        };
        _categories.Text = $"Categories: {label}  ▾";
    }

    private static CheckBox AddBox(FlowLayoutPanel row, string text, bool on)
    {
        var box = new CheckBox
        {
            Anchor = AnchorStyles.None,
            AutoSize = true,
            Text = text,
            Checked = on,
            Margin = new Padding(0, 0, 16, 0)
        };
        row.Controls.Add(box);
        return box;
    }

    private LossQuery CurrentQuery() => new(
        SelectedCategories(),
        _player.Checked,
        _mount.Checked,
        _base.Checked,
        _itemName.Text,
        _availability.SelectedIndex switch
        {
            0 => ItemStatus.Lost,
            1 => ItemStatus.Owned,
            _ => null
        },
        _includeHistory.Checked);

    private void FiltersChanged(object? sender, EventArgs e)
    {
        if (_losses.Count > 0)
        {
            DropFindings();
        }
        _summary.Text = "Results";
        _status.Text = "Press Enter or click Search to apply the filters.";
    }

    private HashSet<string> SelectedCategories() =>
        _kindBoxes
            .Where(pair => pair.Value.Checked)
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void SaveQuery()
    {
        var selected = SelectedCategories();
        _settings.LossCategories = selected.ToList();
        _settings.LossTools = selected.Contains(ItemCategory.Tool);
        _settings.LossWeapons = selected.Contains(ItemCategory.Weapon);
        _settings.LossAlterations = selected.Contains(ItemCategory.Alteration);
        _settings.LossAttachments = selected.Contains(ItemCategory.Attachment);
        _settings.LossAmmo = selected.Contains(ItemCategory.Ammo);
        _settings.LossOther = selected.Contains(ItemCategory.Other);
        _settings.LossPlayer = _player.Checked;
        _settings.LossMount = _mount.Checked;
        _settings.LossBase = _base.Checked;
        AppConfig.Save(_settings);
    }

    private void DropFindings()
    {
        _losses = [];
        _summary.Text = "Results";
        ReplaceResults([]);
    }

    private void Scan()
    {
        var query = CurrentQuery();
        if (!query.AnyKind || !query.AnyPlace)
        {
            MessageBox.Show(
                this,
                "Select at least one item type and one place (player, mount, or base).",
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        SaveQuery();
        var load = ++_load;
        _search.Enabled = false;
        DropFindings();
        _status.Text = "Searching live saves and backups...";
        var watch = AppConfig.WatchFolder(_settings);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            IReadOnlyList<ItemLoss> losses = [];
            string? error = null;
            try
            {
                var zips = _backup.ListHistoryKeys();
                losses = LossFinder.Find(zips, query, watch, new Progress<string>(text => PostStatus(load, text)));
            }
            catch (Exception ex)
            {
                error = ex.Message;
                AppLog.Error("Missing-item search failed.", ex);
            }

            PostUi(load, () =>
            {
                _search.Enabled = true;
                _losses = losses;
                FillProspects();
                ApplyFilter();
                if (error is not null)
                {
                    _status.Text = "Search failed: " + error;
                    MessageBox.Show(
                        this,
                        "Search failed:\n" + error,
                        Text,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            });
        });
    }

    private void PostStatus(int load, string text)
    {
        PostUi(load, () =>
        {
            if (!_search.Enabled)
            {
                _status.Text = text;
            }
        });
    }

    private void PostUi(int load, Action action)
    {
        if (IsDisposed || !IsHandleCreated || load != _load)
        {
            return;
        }

        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed || load != _load)
                {
                    return;
                }

                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    AppLog.Error("Missing-item window update failed.", ex);
                    _search.Enabled = true;
                    _status.Text = "Search failed: " + ex.Message;
                }
            });
        }
        catch (InvalidOperationException)
        {
            // Form was closed while scanning.
        }
    }

    private void FillProspects()
    {
        var previous = _prospect.SelectedItem as string ?? AllProspects;

        _prospect.SelectedIndexChanged -= ProspectChanged;
        _prospect.Items.Clear();
        _prospect.Items.Add(AllProspects);
        // Keep the chosen prospect even when this search found items only elsewhere.
        foreach (var name in _losses.Select(loss => loss.ProspectKey)
                     .Prepend(previous)
                     .Where(name => name != AllProspects)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase))
        {
            _prospect.Items.Add(name);
        }

        _prospect.SelectedItem = previous;
        _prospect.SelectedIndexChanged += ProspectChanged;
    }

    private void ProspectChanged(object? sender, EventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var selected = _prospect.SelectedItem as string;
        var rows = _losses.Where(loss =>
            string.IsNullOrWhiteSpace(selected) ||
            selected == AllProspects ||
            string.Equals(loss.Prospect, selected, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(loss.ProspectKey, selected, StringComparison.OrdinalIgnoreCase)).ToList();

        var recoverable = rows.Count(loss => loss.CanInsert);
        _summary.Text = rows.Count > 0
            ? $"Results  ·  {rows.Count:N0} found  ·  {recoverable:N0} recoverable" +
                (recoverable > 1 ? "     Ctrl+click to select multiple items" : "")
            : _losses.Count > 0
                ? "No matches here. Select All prospects to see results from other worlds."
                : "No matches. Try a different name, category or status.";
        ReplaceResults(rows);
    }

    private static ListViewItem ResultRow(ItemLoss loss)
    {
        var backup = loss switch
        {
            { LastSeenPath.Length: > 0 } => File.Exists(loss.LastSeenPath) ? "Available" : "Missing",
            { Status: ItemStatus.Owned, LastSeenZip.Length: 0 } => "Live only",
            _ => "History only"
        };
        var row = new ListViewItem(
        [
            LossFinder.DisplayName(loss.Name),
            loss.Status.ToString(),
            loss.Quantity.ToString("N0"),
            loss.Kind,
            loss.Location,
            loss.ProspectKey,
            loss.LastSeenTime.ToString("yyyy-MM-dd HH:mm"),
            backup
        ])
        {
            Tag = loss,
            ToolTipText = $"{ItemKinds.ToRowName(loss.Name)}\n{loss.Location} · {loss.ProspectKey}\n" +
                (backup == "Available" ? $"Double-click to locate {loss.LastSeenZip}" : backup),
            ImageKey = ItemIcons.Ensure(loss.Name, loss.Kind),
            UseItemStyleForSubItems = false
        };
        row.SubItems[1].ForeColor = loss.Status switch
        {
            ItemStatus.Lost => Color.SaddleBrown,
            ItemStatus.Owned => Color.DarkGreen,
            _ => SystemColors.GrayText
        };
        return row;
    }

    private void ReplaceResults(List<ItemLoss> rows)
    {
        // Removing the scrollbar can raise Resize while WinForms still exposes deleted rows.
        _updatingResults = true;
        try
        {
            _list.BeginUpdate();
            try
            {
                _list.Items.Clear();
                _list.Items.AddRange(rows.Select(ResultRow).ToArray());
            }
            finally
            {
                _list.EndUpdate();
            }

            if (rows.Count > 0)
            {
                var index = Math.Max(0, rows.FindIndex(loss => loss.CanInsert));
                _list.Items[index].Selected = true;
                _list.Items[index].Focused = true;
                _list.EnsureVisible(index);
            }
        }
        finally
        {
            _updatingResults = false;
        }
        SizeColumns();
        LoadTargets();
    }

    private void UpdateButtons()
    {
        var selected = SelectedLosses();
        var target = SelectedTarget();
        var needed = selected.Sum(loss => loss.Quantity);
        _restoreLive.Enabled = target is { Full: false } && needed > 0 && target.Free >= needed &&
            selected.All(loss => loss.CanInsert &&
                string.Equals(loss.ProspectKey, _listedProspect, StringComparison.OrdinalIgnoreCase));
        _status.Text = target switch
        {
            null when needed == 0 => "Select a result to see its recovery options.",
            null => $"{selected.Count:N0} selected",
            _ when target.Full || target.Free < needed =>
                $"Need {needed:N0} free slots. This destination has {target.Free:N0}. Choose another container.",
            _ => $"{selected.Count:N0} selected  ·  Slots needed: {needed:N0}  ·  {target.Free:N0} free in {target.Place}"
        };
    }

    private InsertTargetChoice? SelectedTarget() =>
        _targets.SelectedItems.Count > 0 ? _targets.SelectedItems[0]?.Tag as InsertTargetChoice : null;

    private List<ItemLoss> SelectedLosses() =>
        _list.SelectedItems.OfType<ListViewItem>()
            .Select(item => item.Tag)
            .OfType<ItemLoss>()
            .ToList();

    private ItemLoss? SelectedLoss() => SelectedLosses().FirstOrDefault();

    private void ResultSelectionChanged(object? sender, EventArgs e)
    {
        if (_updatingResults || _selectionQueued || !IsHandleCreated || Disposing)
        {
            return;
        }

        // Changing rows raises separate deselect and select events.
        _restoreLive.Enabled = false;
        _selectionQueued = true;
        BeginInvoke(() =>
        {
            _selectionQueued = false;
            if (!IsDisposed)
            {
                LoadTargets();
            }
        });
    }

    private static string? SelectionProblem(List<ItemLoss> selected)
    {
        if (selected.Count == 0)
        {
            return "Select a lost item with a backup to see available containers.";
        }
        if (selected.Any(item => !string.Equals(item.ProspectKey, selected[0].ProspectKey, StringComparison.OrdinalIgnoreCase)))
        {
            return "Select items from only one prospect at a time.";
        }
        var unavailable = selected.FirstOrDefault(item => !item.CanInsert);
        return unavailable switch
        {
            null => null,
            { Status: ItemStatus.Owned } => "Already owned. Select only lost items to insert from a backup.",
            { Status: ItemStatus.Unknown } => "The live save could not be checked. Verify the prospect and search again.",
            { LastSeenPath.Length: 0 } => "History only. The original backup is needed to recover this item.",
            _ => "The source backup is unavailable. Search again to refresh the list."
        };
    }

    private void ShowTargetMessage(string message)
    {
        _targets.Visible = false;
        _targetMessage.Text = message;
        _targetMessage.Visible = true;
        _restoreLive.Enabled = false;
    }

    private void ShowMap(ItemLoss? loss)
    {
        if (_map is null) return;
        if (!_search.Enabled)
        {
            _map.ShowSource(null);
            return;
        }
        var prospect = loss?.ProspectKey ?? (_prospect.SelectedIndex > 0 ? _prospect.SelectedItem as string : null);
        MapSource? source = string.IsNullOrWhiteSpace(prospect) ? null :
            loss == null || loss.Status == ItemStatus.Owned
                ? new MapSource(prospect, WatchFolder: AppConfig.WatchFolder(_settings), LiveTime: loss?.LiveTime)
                : new MapSource(prospect, loss.LastSeenPath);
        _map.ShowSource(source, loss?.Location, loss?.Name);
    }

    private void LoadTargets()
    {
        var selected = SelectedLosses();
        ShowMap(selected.FirstOrDefault());
        var problem = SelectionProblem(selected);
        var prospect = problem is null ? selected[0].ProspectKey : null;
        if (prospect is not null && string.Equals(prospect, _listedProspect, StringComparison.OrdinalIgnoreCase))
        {
            UpdateButtons();
            return;
        }

        var load = ++_targetLoad;
        _listedProspect = prospect;
        _choices = [];
        _targetFilter.Enabled = false;
        _targetFilter.Clear();
        _targets.Items.Clear();
        _targetTitle.Text = "Insert into";
        UpdateButtons();
        if (problem is not null)
        {
            ShowTargetMessage(problem);
            return;
        }

        ShowTargetMessage($"Reading containers in {prospect}…");
        var watch = AppConfig.WatchFolder(_settings);
        var search = _load;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var listed = ItemInserter.ListLiveTargets(watch, selected[0]);
            PostUi(search, () =>
            {
                if (load != _targetLoad)
                {
                    return;
                }
                if (listed.Choices.Count == 0)
                {
                    _listedProspect = null;
                    ShowTargetMessage(listed.Error ?? $"No containers found in {prospect}.");
                    return;
                }

                _choices = listed.Choices;
                _targetFilter.Enabled = true;
                ShowTargets();
            });
        });
    }

    private void ShowTargets()
    {
        if (_choices.Count == 0)
        {
            return;
        }

        var filter = _targetFilter.Text.Trim();
        var previous = SelectedTarget()?.Id;
        var needed = SelectedLosses().Sum(item => item.Quantity);
        var rows = _choices.Where(choice => choice.Place.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(choice => new ListViewItem(
            [
                choice.Place,
                $"{choice.Used} / {choice.Capacity}",
                choice.Free.ToString(),
                choice.Full ? "Full" : choice.Free == 0 ? "No free slots" : "Available"
            ])
            {
                Tag = choice,
                ToolTipText = choice.Display,
                ForeColor = choice.Free == 0 ? SystemColors.GrayText : SystemColors.WindowText
            }).ToArray();
        _targetTitle.Text = $"Insert into  ·  {_listedProspect}  ·  {rows.Length:N0} destinations";
        _targets.BeginUpdate();
        try
        {
            _targets.Items.Clear();
            _targets.Items.AddRange(rows);
        }
        finally
        {
            _targets.EndUpdate();
        }
        if (rows.Length == 0)
        {
            ShowTargetMessage("No matching destinations. Clear the destination filter to see all containers.");
            return;
        }

        _targetMessage.Visible = false;
        _targets.Visible = true;
        SizeColumns();
        var pick = rows.FirstOrDefault(row => row.Tag is InsertTargetChoice choice && choice.Id == previous)
            ?? rows.FirstOrDefault(row => row.Tag is InsertTargetChoice { Full: false } choice && choice.Free >= needed)
            ?? rows[0];
        pick.Selected = true;
        pick.Focused = true;
        pick.EnsureVisible();
        UpdateButtons();
    }

    private void OpenLastSeenBackup()
    {
        var loss = SelectedLoss();
        if (loss is null || string.IsNullOrWhiteSpace(loss.LastSeenPath) || !File.Exists(loss.LastSeenPath))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{loss.LastSeenPath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not open {loss.LastSeenPath}: {ex.Message}");
        }
    }

    private void RestoreSelected()
    {
        var losses = SelectedLosses();
        if (_selectionQueued || losses.Count == 0 || losses.Any(loss => !loss.CanInsert ||
            !string.Equals(loss.ProspectKey, _listedProspect, StringComparison.OrdinalIgnoreCase)))
        {
            UpdateButtons();
            return;
        }

        if (GameProcess.IsIcarusRunning())
        {
            MessageBox.Show(
                this,
                "Icarus is running. Close the game, then restore.",
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        var target = SelectedTarget();
        if (target is null)
        {
            MessageBox.Show(
                this,
                "Select a backpack, pouch, or chest first.",
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var needed = losses.Sum(loss => loss.Quantity);
        if (target.Full || target.Free < needed)
        {
            MessageBox.Show(
                this,
                target.Full
                    ? $"{target.Place} is full. Choose another container."
                    : $"{target.Place} has {target.Free} free slot(s); this insert needs {needed}.",
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var watch = AppConfig.WatchFolder(_settings);
        var report = ItemInserter.InspectStructure(watch, losses);
        if (!report.RoundTripOk)
        {
            MessageBox.Show(
                this,
                report.Summary + "\n\nNo files were changed.",
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        var acceptStructure = false;
        if (report.SchemaChanged)
        {
            var extra = report.Added.Count == 0 && report.Removed.Count == 0
                ? ""
                : $"\n\nNew fields in live: {report.Added.Count}\nFields only in backup: {report.Removed.Count}";
            var warn = MessageBox.Show(
                this,
                report.Summary + extra +
                "\n\nInserting into a save whose layout changed (for example after a game update) can corrupt the prospect.\n\nInsert anyway?",
                Text,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (warn != DialogResult.Yes)
            {
                return;
            }

            acceptStructure = true;
        }

        var lines = losses.Take(12)
            .Select(loss => $"• {loss.Quantity:N0} {loss.Name} ({loss.Kind}, {loss.Location}) from {loss.LastSeenZip}");
        var more = losses.Count > 12 ? $"\n• and {losses.Count - 12} more" : "";
        var confirm = MessageBox.Show(
            this,
            $"Insert {needed:N0} stack(s) into:\n{target.Display}\n\n" +
            string.Join("\n", lines) + more +
            "\n\nThis does not replace your live folder. Only the current prospect file is edited. A copy of that file is kept under _IcarusSaveBackup.\n\nContinue?",
            Text,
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
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _restoreLive.Enabled = false;
        UseWaitCursor = true;
        RestoreResult result;
        _watcher.PauseWatching();
        try
        {
            result = ItemInserter.InsertIntoLive(watch, losses, target.Id, acceptStructure);
        }
        finally
        {
            _watcher.ResumeWatching();
            UseWaitCursor = false;
            UpdateButtons();
        }

        _status.Text = result.Message;
        MessageBox.Show(
            this,
            result.Message,
            Text,
            MessageBoxButtons.OK,
            result.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        if (result.Success)
        {
            _listedProspect = null;
            Scan();
        }
    }

    private void SizeColumns()
    {
        if (_updatingResults || _sizing || IsDisposed || Disposing)
        {
            return;
        }

        // Size from the viewport, never from a ListView's transient native rows.
        _sizing = true;
        try
        {
            int Px(int value) => LogicalToDeviceUnits(value);
            var flexible = Math.Max(Px(410), _list.ClientSize.Width - Px(447) - 2);
            var name = flexible * 37 / 100;
            var location = flexible * 37 / 100;
            SetWidths(_list, [name, Px(78), Px(50), Px(90), location,
                flexible - name - location, Px(133), Px(96)]);
            SetWidths(_targets, [Math.Max(Px(220), _targets.ClientSize.Width - Px(356) - 2),
                Px(132), Px(100), Px(124)]);
        }
        finally
        {
            _sizing = false;
        }
    }

    private static void SetWidths(ListView list, int[] widths)
    {
        if (list.IsDisposed || list.Disposing || list.Columns.Count != widths.Length)
        {
            return;
        }
        for (var i = 0; i < widths.Length; i++)
        {
            if (list.Columns[i].Width != widths[i])
            {
                list.Columns[i].Width = widths[i];
            }
        }
    }
}
