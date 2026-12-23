namespace IcarusSaveBackup;

internal sealed class RestoreOptionsForm : Form
{
    private readonly CheckedListBox _choices = new()
    {
        Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, HorizontalScrollbar = true,
        AccessibleName = "Prospects and user data", DisplayMember = nameof(RestoreGroup.Label)
    };
    private readonly ListBox _files = new()
    {
        Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true,
        AccessibleName = "Files to restore"
    };
    private readonly Label _summary = new() { AutoSize = true, Margin = new Padding(3, 10, 3, 2) };
    private readonly Label _warning = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 10) };
    private readonly Button _review = new() { Text = "Review restore...", AutoSize = true, DialogResult = DialogResult.OK };
    private bool _settingAll;

    internal IReadOnlyList<RestoreGroup> SelectedGroups => _choices.CheckedItems.Cast<RestoreGroup>().ToArray();

    internal RestoreOptionsForm(HistoryZip zip, RestoreGroup? selected)
    {
        Text = "Choose what to restore";
        Icon = AppIcon.Current;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = LogicalToDeviceUnits(new Size(560, 470));
        MinimumSize = SizeFromClientSize(LogicalToDeviceUnits(new Size(440, 355)));

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 7
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label
        {
            Text = $"{zip.SavedAt:yyyy-MM-dd HH:mm:ss}  ·  {zip.Name}",
            UseMnemonic = false, AutoSize = true, Margin = new Padding(3, 3, 3, 10)
        }, 0, 0);

        var all = new Button { Text = "Select all", AutoSize = true };
        var clear = new Button { Text = "Clear", AutoSize = true };
        all.Click += (_, _) => SetAll(true);
        clear.Click += (_, _) => SetAll(false);
        var heading = new TableLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 3, RowCount = 1
        };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Controls.Add(new Label { Text = "Available in this backup", AutoSize = true, Anchor = AnchorStyles.Left });
        heading.Controls.Add(all);
        heading.Controls.Add(clear);
        layout.Controls.Add(heading, 0, 1);
        foreach (var group in zip.Stats.Groups) _choices.Items.Add(group, selected == null || group == selected);
        _choices.ItemCheck += (_, e) => { if (!_settingAll) UpdatePreview(e); };
        layout.Controls.Add(_choices, 0, 2);
        layout.Controls.Add(_summary, 0, 3);
        layout.Controls.Add(_files, 0, 4);
        layout.Controls.Add(_warning, 0, 5);
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        layout.Controls.Add(new FlowLayoutPanel
        {
            Anchor = AnchorStyles.Right, AutoSize = true, WrapContents = false, Margin = Padding.Empty,
            Controls = { _review, cancel }
        }, 0, 6);
        Controls.Add(layout);
        AcceptButton = _review;
        CancelButton = cancel;
        ActiveControl = _choices;
        UpdatePreview();
    }

    private void SetAll(bool value)
    {
        _settingAll = true;
        for (var i = 0; i < _choices.Items.Count; i++) _choices.SetItemChecked(i, value);
        _settingAll = false;
        UpdatePreview();
    }

    private void UpdatePreview(ItemCheckEventArgs? pending = null)
    {
        // ItemCheck fires before the new check state is committed.
        var selected = _choices.Items.Cast<RestoreGroup>().Where((group, i) =>
            pending?.Index == i ? pending.NewValue == CheckState.Checked : _choices.GetItemChecked(i)).ToList();
        _files.BeginUpdate();
        try
        {
            _files.Items.Clear();
            foreach (var group in selected)
                foreach (var file in group.Files) _files.Items.Add(file);
        }
        finally { _files.EndUpdate(); }
        _review.Enabled = selected.Count > 0;
        _summary.Text = selected.Count == 0 ? "Select a group to preview its files" : $"Files to restore ({_files.Items.Count})";
        var shared = selected.Any(group => group.IsUserData);
        _warning.ForeColor = shared && !SystemInformation.HighContrast ? Color.DarkRed : SystemColors.ControlText;
        _warning.Text = shared
            ? "User data can roll back characters, profile, loadouts, map exploration and prospect associations across worlds."
            : "Restoring a prospect alone leaves shared character and account files unchanged.";
    }
}
