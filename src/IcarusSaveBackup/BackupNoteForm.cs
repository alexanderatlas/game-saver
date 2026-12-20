namespace IcarusSaveBackup;

internal sealed class BackupNoteForm : Form
{
    private readonly TextBox _note;

    public string Note => _note.Text.Trim();

    public BackupNoteForm(HistoryZip zip)
    {
        Text = "Backup note";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);

        var layout = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        layout.Controls.Add(new Label
        {
            Text = $"{zip.Prospect}  ·  {zip.Name}",
            UseMnemonic = false,
            AutoSize = true,
            MaximumSize = new Size(460, 0)
        });
        _note = new TextBox
        {
            Width = 460,
            MaxLength = BackupService.MaxNoteLength,
            Text = zip.Note,
            PlaceholderText = "For example: Before the lava run",
            Margin = new Padding(3, 10, 3, 4)
        };
        layout.Controls.Add(_note);
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(460, 0),
            ForeColor = SystemColors.GrayText,
            Text = $"Up to {BackupService.MaxNoteLength} characters. Save a blank note to remove it.\n" +
                (zip.Flagged ? "This backup is flagged." : "Flag this backup to keep it from rotating out.")
        });

        var save = new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        layout.Controls.Add(new FlowLayoutPanel
        {
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 12, 0, 0),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Controls = { save, cancel }
        });
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
        ActiveControl = _note;
    }
}
