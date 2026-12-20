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
    private readonly Dictionary<string, CheckBox> _kindBoxes = new(StringComparer.Ordinal);
    private readonly CheckBox _player;
    private readonly CheckBox _mount;
    private readonly CheckBox _base;
    private readonly Button _search;
    private readonly ListView _targets;
    private readonly ListView _list;
    private readonly Label _status;
    private readonly Button _restoreLive;
    private IReadOnlyList<ItemLoss> _losses = [];
    private int _load;
    private int _targetLoad;
    private string? _listedProspect;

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

        Text = "Missing items";
        Icon = AppIcon.Current;
        ShowIcon = true;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        MinimumSize = new Size(1040, 700);
        ClientSize = new Size(1240, 780);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 8,
            Padding = new Padding(16, 16, 16, 12)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 186));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(new Label
        {
            AutoSize = true,
            Text = "Search live inventories and backups. Owned shows current locations. Lost shows missing quantities and their last known locations. Unknown means the live save could not be checked.",
            MaximumSize = new Size(1180, 0),
            Margin = new Padding(0, 0, 0, 8)
        }, 0, 0);

        var kinds = FilterRow("Look for");
        var selectAll = new LinkLabel { Text = "All", AutoSize = true, Margin = new Padding(0, 4, 12, 4) };
        selectAll.LinkClicked += (_, _) =>
        {
            foreach (var box in _kindBoxes.Values)
            {
                box.Checked = true;
            }
        };
        kinds.Controls.Add(selectAll);
        var selected = _settings.LossCategories ?? ItemCategory.DefaultLossCategories.ToList();
        foreach (var category in ItemCategory.All)
        {
            var on = selected.Contains(category, StringComparer.OrdinalIgnoreCase);
            _kindBoxes[category] = AddBox(kinds, ItemCategory.FilterLabel(category), on);
        }
        root.Controls.Add(kinds, 0, 1);

        var places = FilterRow("Look in");
        _player = AddBox(places, "Player", _settings.LossPlayer is not false);
        _mount = AddBox(places, "Mount", _settings.LossMount is not false);
        _base = AddBox(places, "Base", _settings.LossBase is not false);
        _includeHistory = AddBox(places, "Include historical records (3 years)", false);
        root.Controls.Add(places, 0, 2);

        var searchRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8)
        };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _prospect = new ComboBox
        {
            Dock = DockStyle.Fill,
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
            Dock = DockStyle.Fill,
            PlaceholderText = "Item name or ID (partial match)",
            Margin = new Padding(0, 0, 8, 0)
        };
        _availability = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 146,
            Margin = new Padding(0, 0, 8, 0)
        };
        _availability.Items.AddRange(["Lost only", "Still owned", "All items"]);
        _availability.SelectedIndex = 0;
        _search = new Button
        {
            Text = "Search",
            AutoSize = false,
            Size = new Size(118, 34),
            Margin = new Padding(0)
        };
        _search.Click += (_, _) => Scan();
        _search.EnabledChanged += (_, _) =>
        {
            kinds.Enabled = places.Enabled = _itemName.Enabled = _availability.Enabled = _prospect.Enabled = _search.Enabled;
        };
        searchRow.Controls.Add(_prospect, 0, 0);
        searchRow.Controls.Add(_itemName, 1, 0);
        searchRow.Controls.Add(_availability, 2, 0);
        searchRow.Controls.Add(_search, 3, 0);
        root.Controls.Add(searchRow, 0, 3);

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
            ShowItemToolTips = true
        };
        ItemIcons.Bind(_list);
        _list.Columns.Add("Item", 180);
        _list.Columns.Add("Status", 72);
        _list.Columns.Add("Qty", 50);
        _list.Columns.Add("Category", 90);
        _list.Columns.Add("Place", 70);
        _list.Columns.Add("Location", 180);
        _list.Columns.Add("Prospect", 140);
        _list.Columns.Add("Last seen", 140);
        _list.Columns.Add("Last seen backup", 220);
        _list.SelectedIndexChanged += (_, _) =>
        {
            UpdateButtons();
            LoadTargets();
        };
        _list.Resize += (_, _) => SizeColumns();
        _list.DoubleClick += (_, _) => OpenLastSeenBackup();
        root.Controls.Add(_list, 0, 4);

        var targetRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            AutoSize = true,
            Margin = new Padding(0, 8, 0, 0)
        };
        targetRow.Controls.Add(new Label
        {
            Text = "Insert into  (used / capacity · free slots). Selected stacks all go into this container.",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4)
        }, 0, 0);
        _targets = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.FixedSingle,
            MultiSelect = false,
            Height = 150
        };
        _targets.Columns.Add("Destination", 280);
        _targets.Columns.Add("Used", 70);
        _targets.Columns.Add("Free", 70);
        _targets.Columns.Add("Status", 90);
        _targets.SelectedIndexChanged += (_, _) => UpdateButtons();
        targetRow.Controls.Add(_targets, 0, 1);
        root.Controls.Add(targetRow, 0, 5);

        _status = new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 8, 0, 8),
            Text = "Set filters, then Search. Double-click a row to open the backup that last had that item."
        };
        root.Controls.Add(_status, 0, 6);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            AutoSize = true
        };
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
        buttons.Controls.Add(close);
        buttons.Controls.Add(_restoreLive);
        root.Controls.Add(buttons, 0, 7);

        Controls.Add(root);
        CancelButton = close;
        AcceptButton = _search;
        _itemName.TextChanged += FiltersChanged;
        _availability.SelectedIndexChanged += FiltersChanged;
        foreach (var box in _kindBoxes.Values.Concat([_player, _mount, _base, _includeHistory]))
        {
            box.CheckedChanged += FiltersChanged;
        }
    }

    private static FlowLayoutPanel FilterRow(string label)
    {
        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4)
        };
        row.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Margin = new Padding(0, 4, 12, 4)
        });
        return row;
    }

    private static CheckBox AddBox(FlowLayoutPanel row, string text, bool on)
    {
        var box = new CheckBox
        {
            AutoSize = true,
            Text = text,
            Checked = on,
            Margin = new Padding(0, 2, 16, 2)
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
        _list.Items.Clear();
        _targets.Items.Clear();
        _listedProspect = null;
        _restoreLive.Enabled = false;
        _targetLoad++;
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
        DropFindings();
        _search.Enabled = false;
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
                _search.Text = "Search again";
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

        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var loss in rows)
        {
            var location = loss.Location.StartsWith(loss.Place + " · ", StringComparison.OrdinalIgnoreCase)
                ? loss.Location[(loss.Place.Length + 3)..] : loss.Location;
            var backup = loss.LastSeenPath.Length > 0 ? loss.LastSeenZip
                : loss.LastSeenZip.Length > 0 ? $"{loss.LastSeenZip} (history only)"
                : loss.Status == ItemStatus.Owned ? "Live only" : "History only";
            var row = new ListViewItem(
            [
                LossFinder.DisplayName(loss.Name),
                loss.Status.ToString(),
                loss.Quantity.ToString("N0"),
                loss.Kind,
                loss.Place,
                location == loss.Place ? "—" : location,
                string.IsNullOrWhiteSpace(loss.Prospect) ? loss.ProspectKey : loss.Prospect,
                loss.LastSeenTime.ToString("yyyy-MM-dd HH:mm:ss"),
                backup
            ])
            {
                Tag = loss,
                ToolTipText = $"{ItemKinds.ToRowName(loss.Name)}\n{loss.Location}\n" +
                    (loss.LastSeenPath.Length > 0 ? loss.LastSeenPath : backup),
                ImageKey = ItemIcons.Ensure(loss.Name, loss.Kind)
            };
            _list.Items.Add(row);
        }

        _list.EndUpdate();
        SizeColumns();
        UpdateButtons();

        _status.Text = rows.Count > 0
            ? $"{rows.Count:N0} result(s). Only lost items with an available backup can be inserted. Double-click to locate a backup."
            : _losses.Count > 0
                ? "No matches here. Select All prospects to see results from other worlds."
                : "No matching items. Check the categories, place, prospect and status filters.";
        LoadTargets();
    }

    private void UpdateButtons()
    {
        var selected = SelectedLosses();
        var target = SelectedTarget();
        var needed = selected.Sum(loss => loss.Quantity);
        var sameProspect = selected.Count > 0 &&
            selected.All(loss =>
                string.Equals(loss.ProspectKey, selected[0].ProspectKey, StringComparison.OrdinalIgnoreCase));
        var recoverable = selected.All(loss => loss.CanInsert);
        var enough = recoverable &&
            sameProspect &&
            target is not null &&
            !target.Full &&
            target.Free >= needed;
        _restoreLive.Enabled = enough;
        _restoreLive.Text = selected.Count > 1 ? $"Insert {selected.Count} stacks" : "Insert selected";
        if (!recoverable)
        {
            _status.Text = "Only lost items with a retained backup can be inserted. Owned, unknown and history-only rows are read-only.";
        }
        else if (selected.Count > 1 && !sameProspect)
        {
            _status.Text = "Selected rows are from different prospects. Insert one prospect at a time.";
        }
        else if (selected.Count > 0 && target is not null && !enough)
        {
            _status.Text = target.Full
                ? $"{target.Place} is full. Pick a container with free slots."
                : $"{target.Place} has {target.Free} free slot(s); this insert needs {needed}.";
        }
        else if (enough)
        {
            _status.Text = "Choose a destination, then insert the selected lost items.";
        }
    }

    private InsertTargetChoice? SelectedTarget() =>
        _targets.SelectedItems.Count > 0 ? _targets.SelectedItems[0].Tag as InsertTargetChoice : null;

    private List<ItemLoss> SelectedLosses() =>
        _list.SelectedItems.Cast<ListViewItem>()
            .Select(item => item.Tag as ItemLoss)
            .Where(loss => loss is not null)
            .Cast<ItemLoss>()
            .ToList();

    private ItemLoss? SelectedLoss() => SelectedLosses().FirstOrDefault();

    private void LoadTargets()
    {
        var losses = SelectedLosses();
        var loss = losses.FirstOrDefault();
        var prospect = loss is null
            ? null
            : (string.IsNullOrWhiteSpace(loss.ProspectKey) ? loss.Prospect : loss.ProspectKey);
        if (loss is null ||
            string.IsNullOrWhiteSpace(prospect) ||
            losses.Any(item => !item.CanInsert ||
                !string.Equals(item.ProspectKey, loss.ProspectKey, StringComparison.OrdinalIgnoreCase)))
        {
            _targetLoad++;
            _targets.Items.Clear();
            _listedProspect = null;
            UpdateButtons();
            return;
        }

        if (string.Equals(_listedProspect, prospect, StringComparison.OrdinalIgnoreCase) &&
            _targets.Items.Count > 0 &&
            _targets.Items[0].Tag is InsertTargetChoice)
        {
            UpdateButtons();
            return;
        }

        var load = ++_targetLoad;
        _listedProspect = prospect;
        _targets.Items.Clear();
        _targets.Items.Add(new ListViewItem(["Reading live containers...", "", "", ""]));
        _restoreLive.Enabled = false;
        var watch = AppConfig.WatchFolder(_settings);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            InsertTargetList listed;
            try
            {
                listed = ItemInserter.ListLiveTargets(watch, loss);
            }
            catch (Exception ex)
            {
                listed = new InsertTargetList([], ex.Message);
            }

            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed || load != _targetLoad)
                    {
                        return;
                    }

                    _targets.Items.Clear();
                    if (listed.Choices.Count == 0)
                    {
                        _listedProspect = null;
                        _targets.Items.Add(new ListViewItem(
                            [listed.Error ?? "No live backpack, pouch, or chest found for this prospect.", "", "", ""]));
                    }
                    else
                    {
                        foreach (var choice in listed.Choices)
                        {
                            var row = new ListViewItem(
                            [
                                choice.Place,
                                $"{choice.Used}/{choice.Capacity}",
                                choice.Full ? "0" : choice.Free.ToString(),
                                choice.Full ? "Full" : "Has space"
                            ])
                            {
                                Tag = choice,
                                ForeColor = choice.Full ? SystemColors.GrayText : SystemColors.WindowText
                            };
                            _targets.Items.Add(row);
                        }

                        var firstOpen = _targets.Items.Cast<ListViewItem>()
                            .FirstOrDefault(item => item.Tag is InsertTargetChoice choice && !choice.Full);
                        (firstOpen ?? _targets.Items[0]).Selected = true;
                    }

                    UpdateButtons();
                });
            }
            catch (InvalidOperationException)
            {
                // Form was closed while listing targets.
            }
        });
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
        if (losses.Count == 0 || losses.Any(loss => !loss.CanInsert ||
            !string.Equals(loss.ProspectKey, losses[0].ProspectKey, StringComparison.OrdinalIgnoreCase)))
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
        if (_list.Columns.Count == 0)
        {
            return;
        }

        var font = _list.Font;
        var pad = 24;
        var widths = new int[_list.Columns.Count];
        for (var i = 0; i < _list.Columns.Count; i++)
        {
            widths[i] = TextRenderer.MeasureText(_list.Columns[i].Text, font).Width + pad;
        }

        foreach (ListViewItem row in _list.Items)
        {
            for (var i = 0; i < widths.Length && i < row.SubItems.Count; i++)
            {
                var textWidth = TextRenderer.MeasureText(row.SubItems[i].Text, font).Width + pad;
                if (textWidth > widths[i])
                {
                    widths[i] = textWidth;
                }
            }
        }

        widths[0] += ItemIcons.Size + 8;
        var used = 0;
        for (var i = 0; i < widths.Length; i++)
        {
            used += widths[i];
        }

        var extra = _list.ClientSize.Width - used - SystemInformation.VerticalScrollBarWidth;
        if (extra > 0)
        {
            widths[^1] += extra;
        }

        for (var i = 0; i < widths.Length; i++)
        {
            _list.Columns[i].Width = widths[i];
        }
    }
}
