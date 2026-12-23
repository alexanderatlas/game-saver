namespace IcarusSaveBackup;

internal sealed class LossPanel : Panel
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
    private readonly Button _viewBackup = new()
    {
        Text = "View backup", AutoSize = true, MinimumSize = new Size(118, 34),
        Margin = new Padding(8, 0, 0, 0), Enabled = false
    };
    private readonly RowStyle _resultsRow = new(SizeType.Percent, 60);
    private readonly RowStyle _destinationsRow = new(SizeType.Percent, 40);
    private readonly TextBox _review = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BackColor = SystemColors.Window, Visible = false, AccessibleName = "Recovery details"
    };
    private readonly CheckBox _acceptRisk = new()
    {
        Text = "I understand that a changed save layout can corrupt this prospect.",
        ForeColor = Color.Firebrick, AutoSize = true, Visible = false
    };
    private readonly Button _confirm = new()
    {
        Text = "Confirm insert", AutoSize = true, MinimumSize = new Size(150, 34), Visible = false,
        Margin = new Padding(8, 0, 0, 0)
    };
    private sealed record Recovery(List<ItemLoss> Losses, InsertTargetChoice Target, bool SchemaChanged);
    private Recovery? _pending;
    private bool _showingReview;
    private bool _recovered;
    private string? _backupProspect;
    private string[] _knownProspects = [];
    internal Button SearchButton => _search;
    internal TacticalMapPanel? Map => _map;
    internal Button BackButton { get; }
    internal event Action? BackRequested;
    internal event Func<string, bool>? ViewBackupRequested;
    private IReadOnlyList<ItemLoss> _losses = [];
    private int _load;
    private int _targetLoad;
    private string? _listedProspect;
    private IReadOnlyList<InsertTargetChoice> _choices = [];
    private bool _updatingResults;
    private bool _selectionQueued;
    private bool _sizing;

    public LossPanel(
        AppSettings settings,
        BackupService backup,
        SaveWatcher watcher)
    {
        _settings = settings;
        _backup = backup;
        _watcher = watcher;
        AppConfig.Normalize(_settings);

        Dock = DockStyle.Fill;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = settings.ShowLossMap ? 2 : 1,
            RowCount = 8,
            Padding = new Padding(12, 10, 12, 8)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, settings.ShowLossMap ? 70 : 100));
        if (settings.ShowLossMap)
        {
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        }
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(_resultsRow);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(_destinationsRow);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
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
        _prospect.SelectedIndex = 0;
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
        var filterHeight = Math.Max(_itemName.PreferredHeight, _availability.PreferredHeight) + 5;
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
        targetPanel.Controls.Add(_review);
        _review.BringToFront();
        root.Controls.Add(targetPanel, 0, 5);
        root.Controls.Add(_acceptRisk, 0, 6);
        _acceptRisk.CheckedChanged += (_, _) => _confirm.Enabled = _acceptRisk.Checked;

        _status = new Label
        {
            Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty, Text = "Choose filters and press Enter or click Search."
        };

        var buttons = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            Margin = new Padding(0, 10, 0, 0),
            AutoSize = true
        };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        BackButton = new Button
        {
            Text = "Back to backups",
            AutoSize = true,
            MinimumSize = new Size(130, 34),
            Margin = new Padding(8, 0, 0, 0)
        };
        BackButton.Click += (_, _) =>
        {
            if (_showingReview) CancelReview();
            else BackRequested?.Invoke();
        };
        _restoreLive = new Button
        {
            Text = "Insert selected",
            AccessibleDescription = "Review the selected items and destination before confirming the insert.",
            AutoSize = true,
            MinimumSize = new Size(150, 34),
            Margin = new Padding(8, 0, 0, 0),
            Enabled = false
        };
        _restoreLive.Click += (_, _) => ReviewRecovery();
        _confirm.Click += (_, _) => ConfirmRecovery();
        _viewBackup.Click += (_, _) =>
        {
            if (SelectedLoss() is not { } loss) return;
            if (!File.Exists(loss.LastSeenPath))
                _status.Text = "The backup is no longer available. Search again to update results.";
            else if (ViewBackupRequested?.Invoke(loss.LastSeenPath) != true)
                _status.Text = "Backup not shown. Check the filters on Backups or refresh the list.";
        };
        buttons.Controls.Add(_status, 0, 0);
        buttons.Controls.Add(_viewBackup, 1, 0);
        buttons.Controls.Add(_restoreLive, 2, 0);
        buttons.Controls.Add(BackButton, 3, 0);
        buttons.Controls.Add(_confirm, 4, 0);
        root.Controls.Add(buttons, 0, 7);
        if (settings.ShowLossMap)
        {
            _map = new TacticalMapPanel { Margin = new Padding(12, 0, 0, 0) };
            root.SetColumnSpan(searchRow, 2);
            root.SetColumnSpan(filters, 2);
            root.SetColumnSpan(buttons, 2);
            root.SetColumnSpan(_acceptRisk, 2);
            root.Controls.Add(_map, 1, 2);
            root.SetRowSpan(_map, 4);
        }

        Controls.Add(root);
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

    internal void ActivateFor(string? prospect, IEnumerable<HistoryZip> backups)
    {
        _knownProspects = backups.SelectMany(zip => zip.Stats.Groups
                .Select(group => group.Prospect).OfType<string>().Append(zip.Stats.ProspectId))
            .Where(key => !string.IsNullOrWhiteSpace(key)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // Follow a new tree selection, but keep a manual filter when just switching tabs.
        var changed = !string.Equals(prospect, _backupProspect, StringComparison.OrdinalIgnoreCase);
        _backupProspect = prospect;
        FillProspects(changed ? prospect ?? AllProspects : null);
        if (changed && _losses.Count > 0) ApplyFilter();
        else if (_losses.Count == 0) ShowMap(null);
        if (_restoreLive.Enabled && SelectedLosses().Any(loss => !loss.CanInsert))
            LoadTargets();
    }

    internal void FindItem(string name, string kind, string? prospect)
    {
        _itemName.Text = name;
        _availability.SelectedIndex = 0;
        _kindBoxes[ItemCategory.Of(name, kind)].Checked = true;
        _player.Checked = _mount.Checked = _base.Checked = true;
        FillProspects(string.IsNullOrWhiteSpace(prospect) ? AllProspects : prospect);
        Scan(saveFilters: false);
    }

    internal void InvalidateSearch()
    {
        ++_load;
        _search.Enabled = true;
        DropFindings();
        _status.Text = "The live save has changed. Search again to refresh the results.";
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

    private void Scan(bool saveFilters = true)
    {
        var query = CurrentQuery();
        if (!query.AnyKind || !query.AnyPlace)
        {
            _status.Text = "Select at least one category and one place (player, mount, or base).";
            return;
        }

        if (saveFilters)
        {
            try { SaveQuery(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _status.Text = "Could not save search preferences: " + ex.Message;
                return;
            }
        }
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
                    ShowTargetMessage(_status.Text);
                }
            });
        });
    }

    private void PostStatus(int load, string text)
    {
        PostUi(load, () =>
        {
            if (!_search.Enabled && !_showingReview)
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

    private void FillProspects(string? prospect = null)
    {
        var previous = prospect ?? _prospect.SelectedItem as string ?? AllProspects;

        _prospect.SelectedIndexChanged -= ProspectChanged;
        _prospect.Items.Clear();
        _prospect.Items.Add(AllProspects);
        // Keep the chosen prospect even when this search found items only elsewhere.
        foreach (var name in _losses.Select(loss => loss.ProspectKey)
                     .Concat(_knownProspects)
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

    private void ProspectChanged(object? sender, EventArgs e)
    {
        if (_losses.Count > 0) ApplyFilter();
        else ShowMap(null);
    }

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
        if (_showingReview) return;
        var selected = SelectedLosses();
        var target = SelectedTarget();
        var needed = selected.Sum(loss => loss.Quantity);
        _viewBackup.Enabled = selected.Count == 1 && File.Exists(selected[0].LastSeenPath);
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
        if (_updatingResults || _selectionQueued || _showingReview || !IsHandleCreated || Disposing)
        {
            return;
        }

        // Changing rows raises separate deselect and select events.
        _viewBackup.Enabled = _restoreLive.Enabled = false;
        _selectionQueued = true;
        BeginInvoke(() =>
        {
            _selectionQueued = false;
            if (!IsDisposed && !_showingReview)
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

    private void ReviewRecovery()
    {
        var losses = SelectedLosses();
        var target = SelectedTarget();
        if (_selectionQueued || SelectionProblem(losses) != null ||
            !string.Equals(losses[0].ProspectKey, _listedProspect, StringComparison.OrdinalIgnoreCase) ||
            target is null || target.Full || target.Free < losses.Sum(loss => loss.Quantity))
        {
            LoadTargets();
            return;
        }

        if (GameProcess.IsIcarusRunning())
        {
            _status.Text = "Close Icarus before recovering items.";
            return;
        }

        var report = ItemInserter.InspectStructure(AppConfig.WatchFolder(_settings), losses);
        ShowReview(losses, target, report);
    }

    private void ShowReview(List<ItemLoss> losses, InsertTargetChoice target, StructureReport report)
    {
        if (!report.RoundTripOk)
        {
            ShowDetails("Recovery blocked", report.Summary + "\r\n\r\nNo files were changed.");
            return;
        }

        var lines = losses.Select(loss =>
            $"• {loss.Quantity:N0} × {LossFinder.DisplayName(loss.Name)} ({loss.Kind}, {loss.Location}) from {loss.LastSeenZip}");
        var warning = report.SchemaChanged
            ? $"{report.Summary} New fields in live save: {report.Added.Count}. Fields only in backup: {report.Removed.Count}.\r\n\r\n"
            : "";
        var needed = losses.Sum(loss => loss.Quantity);
        ShowDetails($"Review insert  ·  {losses[0].ProspectKey}",
            $"{target.Display}  ·  {needed:N0} slot(s) needed\r\n" +
            $"Only {report.LiveFile} will change. A safety copy will be kept in {BackupService.RestoreSafetyFolderName}.\r\n\r\n" +
            warning + string.Join("\r\n", lines),
            new Recovery(losses, target, report.SchemaChanged));
    }

    private void ShowDetails(string title, string details, Recovery? pending = null)
    {
        _showingReview = true;
        _pending = pending;
        _resultsRow.Height = 40;
        _destinationsRow.Height = 60;
        _search.Enabled = _list.Enabled = false;
        _viewBackup.Visible = false;
        _targetFilter.Visible = _targets.Visible = _targetMessage.Visible = _restoreLive.Visible = false;
        _targetTitle.Text = title;
        _review.Text = details;
        _review.Visible = true;
        _review.Select(0, 0);
        _review.ScrollToCaret();
        _acceptRisk.Checked = false;
        _acceptRisk.Visible = pending is { SchemaChanged: true };
        _confirm.Visible = pending != null;
        _confirm.Enabled = pending is { SchemaChanged: false };
        BackButton.Text = pending == null ? "Back to results" : "Cancel";
        _status.Text = pending == null ? title : pending.SchemaChanged
            ? "Save layout changed. Review the warning before confirming."
            : "Check the items and destination, then click Confirm insert.";
        BackButton.Focus();
    }

    internal void CancelReview()
    {
        if (!_showingReview) return;
        _pending = null;
        _showingReview = false;
        _resultsRow.Height = 60;
        _destinationsRow.Height = 40;
        _review.Visible = _confirm.Visible = _acceptRisk.Visible = false;
        _acceptRisk.Checked = false;
        _viewBackup.Visible = true;
        _search.Enabled = _list.Enabled = _targetFilter.Visible = _restoreLive.Visible = true;
        BackButton.Text = "Back to backups";
        if (_recovered)
        {
            _recovered = false;
            Scan(saveFilters: false);
            return;
        }
        _targetTitle.Text = $"Insert into  ·  {_listedProspect}  ·  {_targets.Items.Count:N0} destinations";
        _targets.Visible = true;
        UpdateButtons();
    }

    private void ConfirmRecovery()
    {
        if (_pending is not { } pending || (pending.SchemaChanged && !_acceptRisk.Checked)) return;
        if (GameProcess.IsIcarusRunning())
        {
            _status.Text = "Icarus is running. Close the game before confirming.";
            return;
        }

        _confirm.Enabled = false;
        UseWaitCursor = true;
        RestoreResult result;
        _watcher.PauseWatching();
        try
        {
            result = ItemInserter.InsertIntoLive(AppConfig.WatchFolder(_settings),
                pending.Losses, pending.Target.Id, pending.SchemaChanged);
        }
        finally
        {
            _watcher.ResumeWatching();
            UseWaitCursor = false;
        }

        _recovered = result.Success;
        ShowDetails(result.Success ? "Recovery complete" : "Recovery failed", result.Message);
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
            var available = _targets.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2;
            SetWidths(_targets, [Math.Max(Px(140), available - Px(300)),
                Px(116), Px(86), Px(98)]);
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
