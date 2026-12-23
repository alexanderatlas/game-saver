namespace IcarusSaveBackup;

internal sealed class BackupFilters : FlowLayoutPanel
{
    private readonly TextBox _search = new() { PlaceholderText = "Notes, prospect, character or ZIP" };
    private readonly TextBox _item = new() { PlaceholderText = "Name or save ID" };
    private readonly DateTimePicker _from = DateBox("From");
    private readonly DateTimePicker _to = DateBox("Through");
    private readonly ComboBox _life = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ToolStripMenuItem _flagged = Option("Flagged");
    private readonly ToolStripMenuItem _automatic = Option("Auto-preserved");
    private readonly ToolStripMenuItem _restored = Option("Restored");
    private readonly ToolStripMenuItem _notes = Option("With notes");
    private readonly System.Windows.Forms.Timer _delay = new() { Interval = 300 };
    private readonly ContextMenuStrip _options = new() { ShowImageMargin = false, ShowCheckMargin = true };

    internal event Action? Changed;
    internal string Item => _item.Text.Trim().Replace('_', ' ');
    internal bool Active => _search.Text.Trim().Length > 0 || Item.Length > 0 || _from.Checked || _to.Checked ||
        _life.SelectedIndex > 0 || _flagged.Checked || _automatic.Checked || _restored.Checked || _notes.Checked;

    internal BackupFilters()
    {
        AutoSize = true;
        WrapContents = true;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        var filter = new Button { Text = "Filters ▼", AutoSize = true, Margin = new Padding(3, 1, 3, 1) };
        var clear = new Button { Text = "Clear", AutoSize = true, Margin = filter.Margin };
        _options.Items.AddRange([_flagged, _automatic, _restored, _notes]);
        filter.ContextMenuStrip = _options;
        filter.Click += (_, _) => _options.Show(filter, 0, filter.Height);
        clear.Click += (_, _) => ClearFilters();
        _life.Items.AddRange(["Any state", "Alive", "Dead"]);
        _life.SelectedIndex = 0;
        _search.AccessibleName = _search.PlaceholderText;
        _item.AccessibleName = "Contains item";
        _life.AccessibleName = "Character state";
        Controls.AddRange([Group(Caption("Search"), _search), Group(Caption("Item"), _item),
            Group(_life, filter), Group(Caption("From"), _from, Caption("To"), _to, clear)]);
        HandleCreated += (_, _) => SizeFields();
        FontChanged += (_, _) => SizeFields();
        DpiChangedAfterParent += (_, _) => SizeFields();
        SizeFields();

        foreach (ToolStripMenuItem option in _options.Items)
        {
            option.CheckedChanged += (_, _) =>
            {
                var count = _options.Items.Cast<ToolStripMenuItem>().Count(o => o.Checked);
                filter.Text = count == 0 ? "Filters ▼" : $"Filters ({count}) ▼";
                Schedule();
            };
        }
        _search.TextChanged += (_, _) => Schedule();
        _item.TextChanged += (_, _) => Schedule();
        _life.SelectedIndexChanged += (_, _) => Schedule();
        _from.ValueChanged += (_, _) => Schedule();
        _to.ValueChanged += (_, _) => Schedule();
        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            Changed?.Invoke();
        };
        Disposed += (_, _) => { _delay.Dispose(); _options.Dispose(); };
    }

    private static DateTimePicker DateBox(string name) => new()
    {
        Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd",
        ShowCheckBox = true, Checked = false, AccessibleName = name
    };

    private void SizeFields()
    {
        int WidthFor(string text, int padding, int minimum) =>
            Math.Max(LogicalToDeviceUnits(minimum), TextRenderer.MeasureText(text, Font).Width + LogicalToDeviceUnits(padding));

        _search.Width = WidthFor(_search.PlaceholderText, 18, 230);
        _item.Width = WidthFor(_item.PlaceholderText, 18, 150);
        _life.Width = WidthFor("Any state", 32, 110);
        // Both the date checkbox and the calendar dropdown take space inside the field.
        _from.Width = _to.Width = WidthFor("2000-12-31", 58, 146);
    }

    private static FlowLayoutPanel Group(params Control[] controls)
    {
        var group = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Left
        };
        foreach (var control in controls) control.Anchor = AnchorStyles.Left;
        group.Controls.AddRange(controls);
        return group;
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true };
    private static ToolStripMenuItem Option(string text) => new(text) { CheckOnClick = true };

    private void Schedule()
    {
        _delay.Stop();
        _delay.Start();
    }

    internal void ClearFilters()
    {
        _search.Clear();
        _item.Clear();
        _from.Checked = _to.Checked = false;
        _life.SelectedIndex = 0;
        foreach (ToolStripMenuItem option in _options.Items) option.Checked = false;
        _delay.Stop();
        Changed?.Invoke();
    }

    internal bool Matches(HistoryZip zip)
    {
        if ((_flagged.Checked && !zip.Flagged) || (_automatic.Checked && !zip.AutoProtected) ||
            (_restored.Checked && !zip.Restored) || (_notes.Checked && zip.FullNote.Length == 0) ||
            (_life.SelectedIndex == 1 && zip.Dead) || (_life.SelectedIndex == 2 && !zip.Dead) ||
            (_from.Checked && zip.SavedAt.Date < _from.Value.Date) || (_to.Checked && zip.SavedAt.Date > _to.Value.Date))
            return false;
        var text = _search.Text.Trim();
        return text.Length == 0 || zip.FullNote.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
            zip.Prospect.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
            zip.Stats.Groups.Any(group => group.Prospect?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true) ||
            zip.Stats.CharacterName.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
            zip.Name.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    internal static List<HistoryZip> WithItem(List<HistoryZip> zips, string item, CancellationToken token)
    {
        var results = new List<HistoryZip>();
        foreach (var zip in zips)
        {
            token.ThrowIfCancellationRequested();
            if (InventoryReader.ContainsItem(zip.Path, item)) results.Add(zip);
        }
        return results;
    }
}
