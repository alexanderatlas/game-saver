namespace IcarusSaveBackup;

public sealed class SaveStatsPanel : Panel
{
    private readonly Label _title;
    private readonly TableLayoutPanel _grid;
    private readonly Label _empty;

    public SaveStatsPanel()
    {
        Dock = DockStyle.Fill;
        Padding = new Padding(0, 0, 4, 0);

        _title = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Height = 28,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "Statistics"
        };

        _empty = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Select one backup to see statistics.",
            ForeColor = SystemColors.GrayText,
            Padding = new Padding(0, 8, 0, 0)
        };

        _grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Visible = false
        };
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var statsHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true
        };
        statsHost.Controls.Add(_empty);
        statsHost.Controls.Add(_grid);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(_title, 0, 0);
        root.Controls.Add(statsHost, 0, 1);
        Controls.Add(root);
    }

    public void ShowEmpty()
    {
        _title.Text = "Statistics";
        _grid.Visible = false;
        _empty.Visible = true;
    }

    internal void ShowStats(SaveSnapshot stats, RestoreGroup? group)
    {
        _empty.Visible = false;
        _grid.SuspendLayout();
        _grid.Controls.Clear();
        _grid.RowStyles.Clear();
        _grid.RowCount = 0;
        _title.Text = string.IsNullOrWhiteSpace(stats.ZipName) ? "Statistics" : stats.ZipName;

        if (group?.Prospect == null)
        {
            AddHeader("Character");
            AddRow("Name", SaveStats.OrDash(stats.CharacterName));
            AddRow("XP", SaveStats.FormatNumber(stats.Xp));
            AddRow("Level tracker", SaveStats.FormatNumber(stats.Level));
            AddRow("Status", stats.HasDeadPlayer ? "Dead" : stats.Abandoned ? "Abandoned" : "Alive",
                stats.HasDeadPlayer ? Color.Firebrick : SystemColors.ControlText);
            AddRow("Last played", stats.LastPlayed?.ToString("yyyy-MM-dd HH:mm") ?? "—");
            AddRow("Talents", SaveStats.FormatNumber(stats.TalentCount));
            AddRow("Location", SaveStats.OrDash(stats.Location));
        }
        if (group?.IsUserData != true)
        {
            AddHeader(group == null ? "Active prospect" : "Prospect");
            AddRow("Name", SaveStats.OrDash(group?.Prospect ?? stats.ProspectId));
            if (group == null || stats.ProspectId.Equals(group.Prospect, StringComparison.OrdinalIgnoreCase))
            {
                AddRow("Map", SaveStats.OrDash(stats.Map));
                AddRow("Biome", SaveStats.OrDash(stats.Biome));
                AddRow("Difficulty", SaveStats.OrDash(stats.Difficulty));
                AddRow("State", SaveStats.OrDash(stats.State));
                AddRow("Time in world", SaveStats.FormatDuration(stats.ElapsedSeconds));
                AddRow("Host", SaveStats.OrDash(stats.Host));
            }
            else
                AddRow("Details", "Only the active prospect has statistics in this backup.");
        }
        if (group?.Prospect == null)
        {
            AddHeader("Workshop");
            AddRow("Credits", SaveStats.FormatNumber(stats.Credits));
            AddRow("Exotics", SaveStats.FormatNumber(stats.Exotics));
            AddRow("Biomass", SaveStats.FormatNumber(stats.Biomass));
            AddRow("Refunds", SaveStats.FormatNumber(stats.Refunds));
            AddRow("Loadouts", SaveStats.FormatNumber(stats.Loadouts));

            AddHeader("Account-wide trackers");
            AddRow("Time survived", SaveStats.FormatHours(stats.TimeSurvived));
            AddRow("Distance", SaveStats.FormatDistance(stats.Distance));
            AddRow("Trees felled", SaveStats.FormatNumber(stats.TreesFelled));
            AddRow("Wood collected", SaveStats.FormatNumber(stats.WoodCollected));
            AddRow("Stone mined", SaveStats.FormatNumber(stats.StoneMined));
            AddRow("Wolf kills", SaveStats.FormatNumber(stats.WolfKills));
            AddRow("Accolades", SaveStats.FormatNumber(stats.Accolades));
            AddRow("Bestiary", Bestiary(stats));
        }

        _grid.Visible = true;
        _grid.ResumeLayout();
    }

    private static string Bestiary(SaveSnapshot stats)
    {
        if (stats.BestiaryAnimals is null && stats.BestiaryFish is null)
        {
            return "—";
        }

        var animals = stats.BestiaryAnimals ?? 0;
        var fish = stats.BestiaryFish ?? 0;
        return $"{animals} animals, {fish} fish";
    }

    private void AddHeader(string text)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 10, 0, 4)
        };
        var row = _grid.RowCount++;
        _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _grid.Controls.Add(label, 0, row);
        _grid.SetColumnSpan(label, 2);
    }

    private void AddRow(string label, string value, Color? valueColor = null)
    {
        var row = _grid.RowCount++;
        _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _grid.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 1, 8, 1)
        }, 0, row);
        _grid.Controls.Add(new Label
        {
            Text = value,
            AutoSize = true,
            ForeColor = valueColor ?? SystemColors.ControlText,
            Margin = new Padding(0, 1, 0, 1)
        }, 1, row);
    }
}
