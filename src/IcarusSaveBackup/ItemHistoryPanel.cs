namespace IcarusSaveBackup;

public sealed class ItemHistoryPanel : Panel
{
    private const string AllProspects = "All prospects";
    private const int MaxRows = 5000;
    private static readonly string[] PlaceNames =
        ["Player", "Pouch", "Mount", "Base", "Workshop", "Loadout", "Other"];

    private readonly AppSettings _settings;
    private readonly ComboBox _range;
    private readonly DateTimePicker _from;
    private readonly DateTimePicker _to;
    private readonly ComboBox _prospect;
    private readonly FlowLayoutPanel _places;
    private readonly Dictionary<string, CheckBox> _placeBoxes = new(StringComparer.Ordinal);
    private readonly FlowLayoutPanel _kinds;
    private readonly Dictionary<string, CheckBox> _kindBoxes = new(StringComparer.Ordinal);
    private readonly TextBox _filter;
    private readonly Button _search;
    private readonly ListView _list;
    private readonly Label _status;
    private int _load;
    private bool _settingRange;
    private bool _loadedOnce;

    public event Action<string>? ZipRequested;

    public ItemHistoryPanel(AppSettings settings)
    {
        _settings = settings;
        Dock = DockStyle.Fill;
        Padding = new Padding(4, 0, 0, 0);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            Text = "Item history",
            Margin = new Padding(0, 0, 0, 2)
        };
        var hint = new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            MaximumSize = new Size(640, 0),
            Margin = new Padding(0, 0, 0, 8),
            Text = "What appeared, left, moved, or changed count between backups. Kept for 3 years in this app, not in the zip list. Zip rotation does not delete it."
        };

        var header = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Margin = new Padding(0)
        };
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(hint, 0, 1);

        var filters = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Margin = new Padding(0, 0, 0, 8)
        };

        var timeRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4)
        };
        _range = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 140,
            Margin = new Padding(0, 0, 8, 4)
        };
        _range.Items.AddRange(
        [
            "Last 24 hours",
            "Last 7 days",
            "Last 30 days",
            "Last year",
            "Last 3 years",
            "Custom"
        ]);
        _range.SelectedIndex = 1;
        _range.SelectedIndexChanged += (_, _) =>
        {
            if (!_settingRange)
            {
                ApplyRange();
                Search();
            }
        };
        _from = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "yyyy-MM-dd HH:mm",
            Width = 148,
            Margin = new Padding(0, 0, 8, 4)
        };
        _to = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "yyyy-MM-dd HH:mm",
            Width = 148,
            Margin = new Padding(0, 0, 8, 4)
        };
        _from.ValueChanged += (_, _) => MarkCustom();
        _to.ValueChanged += (_, _) => MarkCustom();
        _prospect = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 220,
            Margin = new Padding(0, 0, 8, 4)
        };
        _prospect.Items.Add(AllProspects);
        _prospect.SelectedIndex = 0;
        _prospect.SelectedIndexChanged += ProspectChanged;
        timeRow.Controls.Add(new Label
        {
            AutoSize = true,
            Text = "Time",
            Margin = new Padding(0, 6, 6, 0)
        });
        timeRow.Controls.Add(_range);
        timeRow.Controls.Add(_from);
        timeRow.Controls.Add(_to);
        timeRow.Controls.Add(_prospect);

        _places = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4)
        };
        foreach (var place in PlaceNames)
        {
            var box = new CheckBox
            {
                AutoSize = true,
                Text = place,
                Checked = true,
                Margin = new Padding(0, 0, 12, 2)
            };
            box.CheckedChanged += (_, _) => Search();
            _placeBoxes[place] = box;
            _places.Controls.Add(box);
        }

        _kinds = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4)
        };
        foreach (var category in ItemCategory.All)
        {
            var box = new CheckBox
            {
                AutoSize = true,
                Text = ItemCategory.FilterLabel(category),
                Checked = true,
                Tag = category,
                Margin = new Padding(0, 0, 12, 2)
            };
            box.CheckedChanged += (_, _) => Search();
            _kindBoxes[category] = box;
            _kinds.Controls.Add(box);
        }

        var searchRow = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            Margin = new Padding(0)
        };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _filter = new TextBox
        {
            Dock = DockStyle.Fill,
            PlaceholderText = "Filter by item, place, prospect, or zip",
            Margin = new Padding(0, 0, 8, 0)
        };
        _filter.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                Search();
            }
        };
        _search = new Button
        {
            Text = "Show",
            AutoSize = false,
            Size = new Size(88, 28),
            Margin = new Padding(0)
        };
        _search.Click += (_, _) => Search();
        searchRow.Controls.Add(_filter, 0, 0);
        searchRow.Controls.Add(_search, 1, 0);

        filters.Controls.Add(timeRow, 0, 0);
        filters.Controls.Add(_places, 0, 1);
        filters.Controls.Add(_kinds, 0, 2);
        filters.Controls.Add(searchRow, 0, 3);

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.FixedSingle,
            ShowGroups = true,
            ShowItemToolTips = true
        };
        ItemIcons.Bind(_list);
        _list.Columns.Add("Change", 80);
        _list.Columns.Add("Item", 180);
        _list.Columns.Add("Qty", 70);
        _list.Columns.Add("Category", 90);
        _list.Columns.Add("From", 160);
        _list.Columns.Add("To", 160);
        _list.Columns.Add("Prospect", 140);
        _list.DoubleClick += (_, _) => OpenSelectedZip();
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                OpenSelectedZip();
            }
        };

        _status = new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 6, 0, 0),
            Text = "Choose a timeframe and Show. Double-click a row to jump to that backup if it is still on disk."
        };

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(filters, 0, 1);
        root.Controls.Add(_list, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);
        Resize += (_, _) => SizeColumns();
        ApplyRange();
        VisibleChanged += (_, _) =>
        {
            if (Visible && !_loadedOnce && IsHandleCreated)
            {
                Search();
            }
        };
    }

    public void Reload()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        if (_range.SelectedItem as string != "Custom")
        {
            ApplyRange();
        }

        Search();
    }

    private void MarkCustom()
    {
        if (_settingRange)
        {
            return;
        }

        _settingRange = true;
        _range.SelectedItem = "Custom";
        _settingRange = false;
    }

    private void ApplyRange()
    {
        _settingRange = true;
        var now = DateTime.Now;
        var min = ItemHistory.MinAt;
        var label = _range.SelectedItem as string;
        var from = label switch
        {
            "Last 24 hours" => now.AddDays(-1),
            "Last 30 days" => now.AddDays(-30),
            "Last year" => now.AddYears(-1),
            "Last 3 years" => min,
            "Custom" => _from.Value,
            _ => now.AddDays(-7)
        };
        _from.MinDate = DateTimePicker.MinimumDateTime;
        _to.MinDate = DateTimePicker.MinimumDateTime;
        _from.MaxDate = DateTimePicker.MaximumDateTime;
        _to.MaxDate = DateTimePicker.MaximumDateTime;
        _from.Value = ClampDate(from < min ? min : from);
        _to.Value = ClampDate(now);
        _settingRange = false;
    }

    private static DateTime ClampDate(DateTime value)
    {
        if (value < DateTimePicker.MinimumDateTime)
        {
            return DateTimePicker.MinimumDateTime;
        }

        return value > DateTimePicker.MaximumDateTime ? DateTimePicker.MaximumDateTime : value;
    }

    private void Search()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        var load = ++_load;
        _loadedOnce = true;
        _search.Enabled = false;
        _status.Text = "Reading item history...";
        var from = _from.Value;
        var to = _to.Value;
        if (to < from)
        {
            (from, to) = (to, from);
        }

        var prospect = _prospect.SelectedItem as string;
        if (prospect == AllProspects)
        {
            prospect = null;
        }

        var places = _placeBoxes
            .Where(pair => pair.Value.Checked)
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.Ordinal);
        var categories = _kindBoxes
            .Where(pair => pair.Value.Checked)
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.Ordinal);
        var text = _filter.Text;
        var backupFolder = AppConfig.BackupFolder(_settings);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            IReadOnlyList<ItemChange> rows = [];
            IReadOnlyList<string> prospects = [];
            string? error = null;
            try
            {
                ItemHistory.EnsureBackfill(
                    backupFolder,
                    new Progress<string>(message => PostStatus(load, message)));
                prospects = ItemHistory.Prospects();
                rows = ItemHistory.Query(new ItemHistoryQuery(from, to, prospect, places, categories, text));
            }
            catch (Exception ex)
            {
                error = ex.Message;
                AppLog.Error("Item history query failed.", ex);
            }

            PostUi(load, () =>
            {
                _search.Enabled = true;
                FillProspects(prospects, prospect);
                FillRows(rows);
                _status.Text = error is not null
                    ? "Could not read item history: " + error
                    : StatusText(rows, from, to);
                SizeColumns();
            });
        });
    }

    private static string StatusText(IReadOnlyList<ItemChange> rows, DateTime from, DateTime to)
    {
        if (rows.Count == 0)
        {
            return $"No item changes between {from:yyyy-MM-dd HH:mm} and {to:yyyy-MM-dd HH:mm}.";
        }

        var extra = rows.Count > MaxRows ? $" Showing first {MaxRows:N0}." : "";
        return $"{rows.Count:N0} change(s) between {from:yyyy-MM-dd HH:mm} and {to:yyyy-MM-dd HH:mm}.{extra} Double-click a row to open that backup if it is still kept.";
    }

    private void FillProspects(IReadOnlyList<string> prospects, string? selected)
    {
        var previous = selected ?? _prospect.SelectedItem as string;
        _prospect.SelectedIndexChanged -= ProspectChanged;
        _prospect.Items.Clear();
        _prospect.Items.Add(AllProspects);
        foreach (var name in prospects)
        {
            _prospect.Items.Add(name);
        }

        var index = 0;
        if (!string.IsNullOrWhiteSpace(previous))
        {
            for (var i = 0; i < _prospect.Items.Count; i++)
            {
                if (string.Equals(_prospect.Items[i]?.ToString(), previous, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        _prospect.SelectedIndex = _prospect.Items.Count > 0 ? index : -1;
        _prospect.SelectedIndexChanged += ProspectChanged;
    }

    private void ProspectChanged(object? sender, EventArgs e) => Search();

    private void FillRows(IReadOnlyList<ItemChange> rows)
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Groups.Clear();
        var groups = new Dictionary<string, ListViewGroup>(StringComparer.OrdinalIgnoreCase);
        var shown = 0;
        foreach (var row in rows)
        {
            if (shown >= MaxRows)
            {
                break;
            }

            var key = $"{row.At:yyyy-MM-dd HH:mm:ss}|{row.Prospect}|{row.Zip}";
            if (!groups.TryGetValue(key, out var group))
            {
                var from = row.From is { } start
                    ? $"{start:yyyy-MM-dd HH:mm:ss} → {row.At:yyyy-MM-dd HH:mm:ss}"
                    : row.At.ToString("yyyy-MM-dd HH:mm:ss");
                group = new ListViewGroup($"{from}   {row.Prospect}   {row.Zip}");
                groups[key] = group;
                _list.Groups.Add(group);
            }

            var item = new ListViewItem(
            [
                ActionLabel(row.Action),
                row.Name,
                QtyLabel(row),
                ItemCategory.Of(row.Name, row.Kind),
                string.IsNullOrWhiteSpace(row.FromPlace) ? "—" : row.FromPlace,
                string.IsNullOrWhiteSpace(row.ToPlace) ? "—" : row.ToPlace,
                row.Prospect
            ])
            {
                Tag = row,
                Group = group,
                ToolTipText = row.Zip,
                ImageKey = ItemIcons.Ensure(row.Name, row.Kind)
            };
            if (row.Action == "lost")
            {
                item.ForeColor = Color.Firebrick;
            }
            else if (row.Action == "gained")
            {
                item.ForeColor = Color.FromArgb(46, 125, 50);
            }

            _list.Items.Add(item);
            shown++;
        }

        _list.EndUpdate();
    }

    private static string ActionLabel(string action) => action switch
    {
        "gained" => "Gained",
        "lost" => "Lost",
        "moved" => "Moved",
        "count" => "Count",
        _ => action
    };

    private static string QtyLabel(ItemChange row) => row.Action switch
    {
        "count" => $"{row.Before:N0} → {row.After:N0}",
        "moved" => row.Delta.ToString("N0"),
        "gained" => "+" + row.After.ToString("N0"),
        "lost" => "−" + Math.Abs(row.Delta).ToString("N0"),
        _ => row.Delta.ToString("N0")
    };

    private void OpenSelectedZip()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not ItemChange row)
        {
            return;
        }

        ZipRequested?.Invoke(row.Zip);
    }

    private void SizeColumns()
    {
        if (_list.Columns.Count == 0)
        {
            return;
        }

        var font = _list.Font;
        var pad = 24;
        _list.Columns[0].Width = TextRenderer.MeasureText("Moved", font).Width + pad;
        _list.Columns[2].Width = TextRenderer.MeasureText("000,000 → 000,000", font).Width + pad;
        var used = 0;
        for (var i = 0; i < _list.Columns.Count; i++)
        {
            if (i is 1 or 4 or 5)
            {
                continue;
            }

            used += _list.Columns[i].Width;
        }

        var remain = Math.Max(240, _list.ClientSize.Width - used - 8);
        _list.Columns[1].Width = Math.Max(120, remain * 34 / 100);
        _list.Columns[4].Width = Math.Max(80, remain * 33 / 100);
        _list.Columns[5].Width = Math.Max(80, remain * 33 / 100);
    }

    private void PostStatus(int load, string text)
    {
        PostUi(load, () => _status.Text = text);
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

                action();
            });
        }
        catch (InvalidOperationException)
        {
            // Panel closed while reading.
        }
    }
}
