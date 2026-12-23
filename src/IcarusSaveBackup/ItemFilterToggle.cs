namespace IcarusSaveBackup;

// Leave room for the results and map when the category checkboxes wrap to several lines.
internal sealed class ItemFilterToggle : Button
{
    public static TableLayoutPanel FieldRow(Control field, Button button, Button? findLost = null)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = findLost is null ? 2 : 3,
            RowCount = 1,
            Margin = new Padding(3, 0, 3, 4)
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        field.AutoSize = true;
        field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        field.Margin = new Padding(0, 0, 8, 0);
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        if (button is ItemFilterToggle) button.MinimumSize = new Size(172, 0);
        button.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        button.Margin = Padding.Empty;
        row.Controls.Add(field, 0, 0);
        row.Controls.Add(button, 1, 0);
        if (findLost != null)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            findLost.AutoSize = true;
            findLost.Margin = new Padding(6, 0, 0, 0);
            row.Controls.Add(findLost, 2, 0);
        }
        return row;
    }

    public ItemFilterToggle(Panel host, FlowLayoutPanel places, FlowLayoutPanel categories)
    {
        var expanded = false;
        var boxes = places.Controls.OfType<CheckBox>().Concat(categories.Controls.OfType<CheckBox>()).ToArray();
        var defaults = boxes.Select(box => box.Checked).ToArray();
        host.AutoScroll = true;
        void SizeScrollArea()
        {
            if (host.Disposing || host.IsDisposed || !host.Visible) return;

            // Reserve room for the fields and results, then add only the rows that wrapped.
            var height = Math.Max(host.LogicalToDeviceUnits(210), host.Font.Height * 13);
            if (expanded && Visible)
            {
                var width = Math.Max(1, host.ClientSize.Width - host.Padding.Horizontal - places.Margin.Horizontal);
                var available = new Size(width, 0);
                height += places.GetPreferredSize(available).Height + places.Margin.Vertical
                    + categories.GetPreferredSize(available).Height + categories.Margin.Vertical;
            }
            if (height != host.AutoScrollMinSize.Height)
            {
                host.AutoScrollMinSize = new Size(0, height);
            }
        }

        void UpdateLabel()
        {
            var modified = !defaults.SequenceEqual(boxes.Select(box => box.Checked));
            Text = $"Places && categories{(modified ? " •" : "")}  {(expanded ? "▲" : "▼")}";
        }
        void SetExpanded(bool value)
        {
            var rows = places.Parent;
            rows?.SuspendLayout();
            try
            {
                expanded = value;
                places.Visible = categories.Visible = expanded;
                SizeScrollArea();
                UpdateLabel();
            }
            finally
            {
                rows?.ResumeLayout();
            }
        }
        foreach (var box in boxes) box.CheckedChanged += (_, _) => UpdateLabel();
        host.ClientSizeChanged += (_, _) => SizeScrollArea();
        VisibleChanged += (_, _) => SizeScrollArea();
        FontChanged += (_, _) => SizeScrollArea();
        Click += (_, _) => SetExpanded(!expanded);
        SetExpanded(false);
    }
}
