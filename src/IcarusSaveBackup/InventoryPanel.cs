namespace IcarusSaveBackup;

public sealed class InventoryPanel : Panel
{
    private const string AllProspects = "All prospects";
    private const string AllBases = "All bases";
    private static readonly HashSet<string> BiomeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Forest", "Grasslands", "Arctic", "Desert", "Swamp", "Tundra", "Limestone",
        "Riverlands", "Canyon", "Volcanic", "Lava", "Ashlands"
    };

    private readonly Label _title;
    private readonly Label _empty;
    private readonly FlowLayoutPanel _places;
    private readonly Dictionary<string, CheckBox> _placeBoxes = new(StringComparer.Ordinal);
    private readonly FlowLayoutPanel _kinds;
    private readonly Dictionary<string, CheckBox> _kindBoxes = new(StringComparer.Ordinal);
    private readonly ComboBox _prospect;
    private readonly TextBox _filter;
    private readonly Label _status;
    private readonly ListView _list;
    private readonly TableLayoutPanel _content;
    private string? _zipPath;
    private string _zipName = "";
    private RestoreGroup? _scope;
    private IReadOnlyList<InventoryItem> _items = [];
    private IReadOnlyList<InventoryItem>? _pending;
    private int _pendingLoad;
    private int _load;
    private bool _fillingProspects;
    private bool _ready;

    public InventoryPanel()
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(0, 0, 4, 0);

        _title = new Label
        {
            Dock = DockStyle.Top,
            Padding = new Padding(3, 0, 3, 0),
            AutoSize = false,
            Height = 28,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "Inventory"
        };

        _empty = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Select one backup to see inventory.",
            ForeColor = SystemColors.GrayText,
            Padding = new Padding(0, 8, 0, 0)
        };

        var rowMargin = new Padding(3, 0, 3, 4);
        _places = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = rowMargin
        };
        string[] places = ["Player", "Pouch", "Mount", "Workshop", "Loadout", "Other", AllBases,
            .. Enum.GetValues<BaseKind>().Select(BaseSite.Filter)];
        foreach (var place in places)
        {
            var box = new CheckBox
            {
                AutoSize = true,
                Text = place,
                Margin = new Padding(0, 0, 12, 2)
            };
            box.CheckedChanged += (_, _) => ApplyFilter();
            _placeBoxes[place] = box;
            _places.Controls.Add(box);
        }

        _kinds = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = rowMargin
        };
        foreach (var category in ItemCategory.All)
        {
            var box = new CheckBox
            {
                AutoSize = true,
                Text = ItemCategory.FilterLabel(category),
                Margin = new Padding(0, 0, 12, 2)
            };
            box.CheckedChanged += (_, _) => ApplyFilter();
            _kindBoxes[category] = box;
            _kinds.Controls.Add(box);
        }

        _prospect = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        _prospect.SelectedIndexChanged += (_, _) =>
        {
            if (!_fillingProspects)
            {
                ApplyFilter();
            }
        };

        _filter = new TextBox
        {
            Dock = DockStyle.Fill,
            PlaceholderText = "Filter by item, base, grid or location",
            Margin = rowMargin
        };
        _filter.TextChanged += (_, _) => ApplyFilter();

        _status = new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = rowMargin
        };

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            ShowItemToolTips = true,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.FixedSingle,
            Scrollable = true
        };
        ItemIcons.Bind(_list);
        _list.Columns.Add("Item", 160);
        _list.Columns.Add("Qty", 50);
        _list.Columns.Add("Category", 90);
        _list.Columns.Add("Place", 80);
        _list.Columns.Add("Grid", 56);
        _list.Columns.Add("Location", 160);
        _list.Columns.Add("Prospect", 140);
        var findLost = new Button { Text = "Find lost items", Enabled = false };
        findLost.Click += (_, _) =>
        {
            if (SelectedItem is { } item)
                FindLostRequested?.Invoke(item.Name, item.Kind, item.Prospect);
        };
        _list.SelectedIndexChanged += (_, _) =>
        {
            findLost.Enabled = _list.SelectedIndices.Count == 1;
            MapChanged?.Invoke();
        };

        var toggle = new ItemFilterToggle(this, _places, _kinds);
        _content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6
        };
        _content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 5; i++)
        {
            _content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }
        _content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _content.Controls.Add(ItemFilterToggle.FieldRow(_prospect, toggle), 0, 0);
        _content.Controls.Add(_places, 0, 1);
        _content.Controls.Add(_kinds, 0, 2);
        _content.Controls.Add(ItemFilterToggle.FieldRow(_filter, findLost), 0, 3);
        _content.Controls.Add(_status, 0, 4);
        _content.Controls.Add(_list, 0, 5);
        Controls.Add(_content);
        Controls.Add(_empty);
        Controls.Add(_title);
        Resize += (_, _) => SizeColumns();
        VisibleChanged += (_, _) =>
        {
            if (Visible)
            {
                ShowWhenVisible();
            }
        };
        HandleCreated += (_, _) => ShowWhenVisible();

        ShowEmpty();
    }

    internal event Action? MapChanged;
    internal event Action<string, string, string>? FindLostRequested;
    internal InventoryItem? SelectedItem => _list.SelectedItems.Count == 0 ? null : _list.SelectedItems[0].Tag as InventoryItem;
    internal string? MapProspect => _ready ? SelectedProspect() : null;

    public void ShowEmpty()
    {
        _zipPath = null;
        _zipName = "";
        _items = [];
        _pending = null;
        _ready = false;
        _load++;
        _title.Text = "Inventory";
        _empty.Visible = true;
        _empty.Text = "Select one backup to see inventory.";
        _content.Visible = false;

        _list.Items.Clear();
        _status.Text = "";
    }

    internal void ShowForZip(string zipPath, string zipName, RestoreGroup? scope = null)
    {
        _scope = scope;
        _zipPath = zipPath;
        _zipName = zipName;
        _items = [];
        _pending = null;
        _ready = false;
        _title.Text = string.IsNullOrWhiteSpace(zipName) ? "Inventory" : zipName;
        _empty.Visible = false;
        _content.Visible = true;

        var path = zipPath;
        var load = ++_load;
        _list.Items.Clear();
        _status.Text = "Reading inventory...";
        SetFiltersEnabled(false);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            IReadOnlyList<InventoryItem> items;
            try
            {
                items = InventoryReader.ForZip(path, includeSites: true);
            }
            catch
            {
                items = [];
            }

            FinishLoad(load, items);
        });
    }

    private void FinishLoad(int load, IReadOnlyList<InventoryItem> items)
    {
        if (IsDisposed || load != _load)
        {
            return;
        }

        void Apply()
        {
            if (IsDisposed || load != _load)
            {
                return;
            }

            _pending = null;
            _items = _scope == null ? items : items.Where(item => _scope.IsUserData
                ? string.IsNullOrWhiteSpace(item.Prospect)
                : string.Equals(_scope.Prospect, item.Prospect, StringComparison.OrdinalIgnoreCase)).ToList();
            _ready = true;
            SetFiltersEnabled(true);
            FillProspectFilter();
            ApplyFilter();
        }

        if (!IsHandleCreated)
        {
            _pending = items;
            _pendingLoad = load;
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(Apply);
            }
            catch (InvalidOperationException)
            {
                _pending = items;
                _pendingLoad = load;
            }

            return;
        }

        Apply();
    }

    private void ShowWhenVisible()
    {
        if (!Visible || IsDisposed)
        {
            return;
        }

        if (_pending is not null && _pendingLoad == _load)
        {
            FinishLoad(_pendingLoad, _pending);
            return;
        }

        if (!_ready && _zipPath is not null && _pending is null)
        {
            ShowForZip(_zipPath, _zipName, _scope);
            return;
        }

        if (_ready && _list.Items.Count == 0 && _items.Count > 0)
        {
            ApplyFilter();
        }
    }

    private void SetFiltersEnabled(bool enabled)
    {
        _filter.Enabled = enabled;
        _places.Enabled = enabled;
        _kinds.Enabled = enabled;
        _prospect.Enabled = enabled && _scope == null;
    }

    private void ApplyFilter()
    {
        var places = SelectedPlaces();
        var kinds = SelectedKinds();
        var prospect = SelectedProspect();
        var tokens = _filter.Text
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var rows = _items.Where(item =>
            (places.Count == 0 || places.Contains(PlaceGroup(item.Source)) ||
                item.Site is { } site && (places.Contains(AllBases) || places.Contains(BaseSite.Filter(site.Kind)))) &&
            (kinds.Count == 0 || KindMatches(item, kinds)) &&
            (prospect is null || string.Equals(item.Prospect, prospect, StringComparison.OrdinalIgnoreCase)) &&
            MatchesTokens(item, tokens)).ToList();

        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var item in rows)
        {
            var split = SplitSource(item);
            var kind = ItemKinds.Resolve(item.Name, item.Kind);
            var category = ItemCategory.Of(item.Name, kind);
            _list.Items.Add(new ListViewItem(
            [
                item.Name,
                item.Count.ToString("N0"),
                Dash(category),
                split.Place,
                Dash(split.Grid),
                Dash(split.Location),
                Dash(item.Prospect)
            ])
            {
                Tag = item,
                ToolTipText = item.Site == null ? item.Source : $"{item.Site.Label}\n{item.Source}",
                ImageKey = ItemIcons.Ensure(item.Name, kind)
            });
        }

        _list.EndUpdate();
        SizeColumns();
        MapChanged?.Invoke();

        var stacks = rows.Count;
        var qty = rows.Sum(item => item.Count);
        if (_items.Count == 0)
        {
            _status.Text = "No inventory items in this save.";
            return;
        }

        if (stacks == 0)
        {
            _status.Text = "No items match this filter.";
            return;
        }

        var scopeParts = places.OrderBy(place => place, StringComparer.Ordinal)
            .Concat(kinds.OrderBy(kind => kind, StringComparer.Ordinal))
            .ToList();
        var scope = scopeParts.Count == 0 ? "all" : string.Join(", ", scopeParts);
        _status.Text = $"{stacks} item stack(s), {qty:N0} total · {scope}" +
            (rows.Count == _items.Count ? "" : $" (of {_items.Count})");
    }

    private void FillProspectFilter()
    {
        _fillingProspects = true;
        try
        {
            var previous = _prospect.SelectedItem as string;
            _prospect.Items.Clear();
            if (_scope != null)
            {
                _prospect.Items.Add(_scope.Prospect ?? "User data");
                _prospect.SelectedIndex = 0;
                return;
            }
            _prospect.Items.Add(AllProspects);
            foreach (var name in _items
                         .Select(item => item.Prospect)
                         .Where(prospect => !string.IsNullOrWhiteSpace(prospect))
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(prospect => prospect, StringComparer.CurrentCultureIgnoreCase))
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
        }
        finally
        {
            _fillingProspects = false;
        }
    }

    private string? SelectedProspect()
    {
        if (_prospect.SelectedIndex <= 0 || _prospect.SelectedItem is not string name)
        {
            return null;
        }

        return string.Equals(name, AllProspects, StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    private static string Dash(string value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value;

    private static (string Place, string Grid, string Location) SplitSource(InventoryItem item)
    {
        var source = item.Source;
        var place = PlaceGroup(source);
        var parts = source.Split(" · ", StringSplitOptions.None);
        var rest = parts.Length > 1 ? parts.Skip(1).ToArray() : [];
        var grid = "";
        var location = "";

        if (place == "Base")
        {
            if (rest.Length > 0 && IsWhereToken(rest[0]))
            {
                grid = rest[0];
                location = string.Join(" · ", rest.Skip(1));
            }
            else
            {
                location = string.Join(" · ", rest);
            }
        }
        else if (place == "Pouch")
        {
            location = string.Join(" · ", rest);
            if (rest.Length >= 2 &&
                rest[0].Equals("Base", StringComparison.OrdinalIgnoreCase) &&
                IsWhereToken(rest[1]))
            {
                grid = rest[1];
            }
        }
        else if (place == "Mount")
        {
            location = string.Join(" · ", rest);
        }
        else if (place == "Loadout")
        {
            location = source;
        }
        else if (rest.Length > 0)
        {
            location = string.Join(" · ", rest);
        }

        if (item.Site is { } site)
        {
            if (place == "Pouch")
            {
                location = site.Label;
            }
            else
            {
                place = BaseSite.Filter(site.Kind);
                if (site.Name.Length > 0) location = $"{site.Name} · {location}";
            }
        }
        return (place, grid, location);
    }

    private static bool IsWhereToken(string value) =>
        InventoryReader.IsMapSquare(value) || BiomeNames.Contains(value);

    private HashSet<string> SelectedPlaces() =>
        _placeBoxes
            .Where(pair => pair.Value.Checked)
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.Ordinal);

    private HashSet<string> SelectedKinds() =>
        _kindBoxes
            .Where(pair => pair.Value.Checked)
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.Ordinal);

    private static bool KindMatches(InventoryItem item, HashSet<string> kinds)
    {
        var resolved = ItemKinds.Resolve(item.Name, item.Kind);
        return kinds.Contains(ItemCategory.Of(item.Name, resolved));
    }

    private static string PlaceGroup(string source)
    {
        if (source.StartsWith("Pouch", StringComparison.OrdinalIgnoreCase))
        {
            return "Pouch";
        }

        if (source.StartsWith("Player", StringComparison.OrdinalIgnoreCase))
        {
            return "Player";
        }

        if (source.StartsWith("Base", StringComparison.OrdinalIgnoreCase))
        {
            return "Base";
        }

        if (source.Equals("Workshop", StringComparison.OrdinalIgnoreCase))
        {
            return "Workshop";
        }

        if (source.StartsWith("Loadout", StringComparison.OrdinalIgnoreCase))
        {
            return "Loadout";
        }

        if (source.StartsWith("Mount", StringComparison.OrdinalIgnoreCase))
        {
            return "Mount";
        }

        return "Other";
    }

    private static bool MatchesTokens(InventoryItem item, string[] tokens)
    {
        var split = SplitSource(item);
        foreach (var token in tokens)
        {
            if (!item.Name.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !item.Source.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !item.Kind.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !ItemCategory.Of(item.Name, item.Kind).Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !item.Prospect.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !split.Place.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !split.Grid.Contains(token, StringComparison.CurrentCultureIgnoreCase) &&
                !split.Location.Contains(token, StringComparison.CurrentCultureIgnoreCase))
            {
                return false;
            }
        }

        return true;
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

        widths[0] += 8 + ItemIcons.Size;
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

        var used = 0;
        for (var i = 0; i < widths.Length; i++)
        {
            used += widths[i];
        }

        var extra = _list.ClientSize.Width - used - SystemInformation.VerticalScrollBarWidth;
        if (extra > 0)
        {
            widths[0] += extra;
        }

        for (var i = 0; i < widths.Length; i++)
        {
            _list.Columns[i].Width = widths[i];
        }
    }
}
