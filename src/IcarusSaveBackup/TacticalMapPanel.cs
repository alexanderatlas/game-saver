namespace IcarusSaveBackup;

internal sealed class TacticalMapPanel : UserControl
{
    private readonly TacticalGrid _grid = new();
    private readonly Label _title = Line();
    private readonly Label _sector = Line();
    private readonly Label _key = Line();
    private readonly Button _expand = new() { Text = "Expand", UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText };
    private readonly Button _bases = new()
    {
        Text = "Bases ▼", AutoSizeMode = AutoSizeMode.GrowAndShrink,
        UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText
    };
    private readonly ContextMenuStrip _baseMenu = new() { ShowImageMargin = false, ShowCheckMargin = true };
    private readonly ToolStripMenuItem _individualBuildings = new("Show individual buildings") { CheckOnClick = true };
    private readonly ListBox _items = new()
    {
        BorderStyle = BorderStyle.None, IntegralHeight = false, HorizontalScrollbar = true,
        BackColor = Color.FromArgb(19, 34, 48), ForeColor = Color.WhiteSmoke, AccessibleName = "Sector details"
    };
    private readonly FlowLayoutPanel _legend = new() { WrapContents = true };
    private readonly ToolTip _tips = new();
    private readonly System.Windows.Forms.Timer _delay = new() { Interval = 160 };
    private CancellationTokenSource? _loading;
    private MapSource? _source;
    private string? _location;
    private string? _item;
    private BaseSite? _site;
    private TacticalMapData? _map;
    private BiomeLayer? _layer;
    private readonly bool _large;

    private static Label Line() => new()
    {
        AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft
    };

    internal Button ExpandButton => _expand;

    public TacticalMapPanel(bool large = false)
    {
        _large = large;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BackColor = _grid.BackColor;
        ForeColor = Color.WhiteSmoke;
        _sector.ForeColor = Color.Gold;
        _key.ForeColor = Color.LightSteelBlue;
        _tips.SetToolTip(_expand, large ? "Return to the previous view (Esc)" : "Open a larger map · Wheel to zoom · Drag to pan · Home resets");
        _grid.SelectionChanged += ShowSector;
        if (large) _expand.Text = "Back";
        _tips.SetToolTip(_bases, "Show or hide bases and equipment, or switch between settlements and individual buildings.");
        foreach (var kind in Enum.GetValues<BaseKind>())
        {
            var option = new ToolStripMenuItem(BaseSite.Filter(kind))
            {
                CheckOnClick = true, Checked = true, Tag = kind
            };
            option.CheckedChanged += (_, _) =>
            {
                _grid.ShowSites(kind, option.Checked);
                ShowSector();
            };
            _baseMenu.Items.Add(option);
        }
        _baseMenu.Items.Add(new ToolStripSeparator());
        _baseMenu.Items.Add(_individualBuildings);
        _individualBuildings.CheckedChanged += (_, _) =>
        {
            _grid.ShowIndividualBuildings(_individualBuildings.Checked);
            ShowSector();
        };
        _bases.Click += (_, _) => _baseMenu.Show(_bases, new Point(0, _bases.Height));
        _delay.Tick += async (_, _) => await LoadSource();
        Controls.AddRange([_grid, _title, _sector, _expand, _items, _legend, _key, _bases]);
        ClearMap("Select a prospect or backup.");
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_key == null || Controls.Count == 0) return;
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        var line = Font.Height + 6;
        var wide = w >= h || _large;
        var side = Math.Max(0, wide ? Math.Min(h, w - Math.Min(w / 2, 16 * line))
                                    : Math.Min(w, h - line * 8));
        _grid.SetBounds(0, 0, wide ? side : w, side);
        var x = (wide ? side : 0) + 8;
        var y = (wide ? 0 : side) + 4;
        var width = Math.Max(0, w - x - 8);
        var button = line * 3 + 6;
        _expand.SetBounds(w - button - 6, y, button, line + 3);
        _title.SetBounds(x, y, Math.Max(0, width - button - 4), line + 3);
        y += line + 4;
        _sector.SetBounds(x, y, width, line);
        y += line;
        var menuSize = _bases.GetPreferredSize(Size.Empty);
        var bottom = h - menuSize.Height - 3;
        _bases.SetBounds(x + width - menuSize.Width, bottom, menuSize.Width, menuSize.Height);
        _key.SetBounds(x, bottom, Math.Max(0, width - menuSize.Width - 4), menuSize.Height);
        var legendHeight = Math.Min(Math.Max(0, bottom - y - 2 * line),
            _legend.GetPreferredSize(new Size(Math.Max(1, width), 0)).Height);
        _legend.SetBounds(x, bottom - legendHeight, width, legendHeight);
        _items.SetBounds(x, y, width, Math.Max(0, bottom - legendHeight - y - 2));
    }

    public void ShowSource(MapSource? source, string? location = null, string? item = null, BaseSite? site = null)
    {
        if (IsDisposed || Disposing) return;
        _location = location;
        _item = item;
        _site = site;
        if (site != null) BaseOption(site.Kind).Checked = true;
        if (_source == source && _map != null)
        {
            FocusItem();
            return;
        }
        if (_source == source && (_loading != null || _delay.Enabled)) return;
        _loading?.Cancel();
        _delay.Stop();
        _source = source;
        ClearMap(source == null ? "Select a prospect or backup." : $"Reading {source.Prospect}…");
        if (source != null) _delay.Start();
    }

    private void ClearMap(string message)
    {
        _map = null;
        _layer = null;
        _grid.SetMap(null, null);
        _expand.Enabled = _bases.Enabled = false;
        _title.Text = "Tactical map";
        _tips.SetToolTip(_title, null);
        _key.Text = "Click a sector · Wheel to zoom · Drag to pan · Home resets";
        _tips.SetToolTip(_key, _key.Text);
        _sector.Text = message;
        _tips.SetToolTip(_sector, message);
        _items.Items.Clear();
        while (_legend.Controls.Count > 0) _legend.Controls[0].Dispose();
        PerformLayout();
    }

    private async Task LoadSource()
    {
        _delay.Stop();
        if (_source is not { } source || IsDisposed) return;
        using var request = new CancellationTokenSource();
        _loading = request;
        var token = request.Token;
        try
        {
            var (data, colors) = await Task.Run(() =>
            {
                var map = TacticalMapData.Read(source, token);
                token.ThrowIfCancellationRequested();
                return (map, new BiomeLayer(map.Caves, token));
            }, token);
            if (!token.IsCancellationRequested && !IsDisposed)
            {
                Display(data, colors);
                FocusItem();
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !IsDisposed)
            {
                ClearMap("Map unavailable: " + ex.Message);
            }
        }
        finally
        {
            if (_loading == request) _loading = null;
        }
    }

    private void Display(TacticalMapData map, BiomeLayer layer)
    {
        _map = map;
        _layer = layer;
        _grid.SetMap(map, layer);
        var snapshot = _source?.WatchFolder != null ? "Live" :
            string.IsNullOrEmpty(_source?.Archive) ? "History only" : "Backup";
        var world = string.IsNullOrEmpty(map.World) ? "" : $" · {map.World}";
        _title.Text = $"{snapshot}{world} · {map.Prospect}";
        _tips.SetToolTip(_title, $"{_title.Text}\n{Path.GetFileName(_source?.Archive)}".TrimEnd());
        _expand.Enabled = true;
        _bases.Enabled = map.Sectors.Values.Any(s => s.Sites.Count != 0);
        if (_bases.Enabled)
        {
            foreach (var kind in Enum.GetValues<BaseKind>())
            {
                _legend.Controls.Add(new Label
                {
                    AutoSize = true, Text = kind == BaseKind.Unknown ? "• Unclassified equipment" : $"⌂ {BaseSite.Filter(kind)}",
                    Margin = new Padding(0, 2, 8, 0),
                    ForeColor = TacticalGrid.SiteColor(kind)
                });
            }
            _legend.SetFlowBreak(_legend.Controls[^1], true);
        }
        var biomes = map.Caves.Select(c => c.Biome).OfType<string>().Distinct().Order().ToList();
        if (biomes.Count > 0)
        {
            biomes.Insert(0, "Estimated:");
        }
        foreach (var name in biomes)
        {
            _legend.Controls.Add(new Label
            {
                AutoSize = true, Text = name, Margin = new Padding(0, 2, 8, 0),
                ForeColor = name == "Estimated:" ? Color.LightSteelBlue : BiomeLayer.Tint(name)
            });
        }
        PerformLayout();
    }

    private void FocusItem()
    {
        _grid.SelectSquare(_item != null ? _map?.Locate(_location) :
            _map?.Player ?? _map?.Sectors.Keys.FirstOrDefault());
    }

    private ToolStripMenuItem BaseOption(BaseKind kind) =>
        _baseMenu.Items.OfType<ToolStripMenuItem>().First(entry => Equals(entry.Tag, kind));

    private static string StackLabel(InventoryItem stack)
    {
        var location = stack.Site == null ? stack.Source :
            stack.Source.Replace("Base · ", stack.Site.Label + " · ", StringComparison.Ordinal);
        return $"{stack.Count:N0} × {LossFinder.DisplayName(stack.Name)} · {location}";
    }

    private void ShowSector()
    {
        if (_map == null) return;
        var square = _grid.Selected;
        var sector = square == null ? null : _map.Sectors.GetValueOrDefault(square);
        var zone = square == null ? null : _layer?.At(square);
        var caves = _map.Caves.Count(c => TacticalMapData.Square(c.Position) == square);
        var title = square ?? (_item == null ? "Select a sector" : "Location unavailable");
        if (zone != null) title += $" · {zone} (est.)";
        if (caves > 0) title += $" · {caves} cave(s)";
        _sector.Text = title;
        _tips.SetToolTip(_sector, title);
        _items.BeginUpdate();
        _items.Items.Clear();
        bool Matches(InventoryItem stack) => stack.Name == _item && stack.Source == _location &&
            (_site == null || _site == stack.Site);
        if (_item != null && _map.Locate(_location) == square && sector?.Items.Any(Matches) != true)
        {
            _items.Items.Add($"{LossFinder.DisplayName(_item)} · {_location}");
        }
        if (square != null)
        {
            // A settlement's center can fall in a sector with no equipment of its own.
            sector ??= new TacticalMapData.Sector();
            var visible = sector.Items.Where(item => _grid.Shows(item.Site));
            foreach (var stack in visible.Where(Matches))
            {
                _items.Items.Add(StackLabel(stack));
            }
            foreach (var house in _grid.VisibleHouses.Where(h => TacticalMapData.Square(h.Position) == square).OrderBy(h => h.Site.Kind))
            {
                var label = house.Site.Kind == BaseKind.Unknown ? "• Unclassified equipment" : $"⌂ {house.Site.Label}";
                if (house.Site.Kind == BaseKind.Player) label += $" · {house.Counts}";
                _items.Items.Add($"{label} · {house.Offset}");
            }
            foreach (var group in sector.Markers.GroupBy(m => m.Name))
            {
                _items.Items.Add(group.Count() > 1 ? $"{group.Key} × {group.Count()}" : group.Key);
            }
            foreach (var stack in visible.Where(s => !Matches(s)).OrderBy(s => s.Name))
            {
                _items.Items.Add(StackLabel(stack));
            }
            if (_items.Items.Count == 0 && sector.Sites.Count > 0 && !sector.Sites.Any(_grid.Shows))
                _items.Items.Add("Hidden by base filters.");
        }
        var historyOnly = string.IsNullOrEmpty(_source?.Archive) && _source?.WatchFolder == null;
        if (historyOnly || _items.Items.Count == 0)
        {
            _items.Items.Add(historyOnly ? "Original snapshot unavailable." : "No mapped inventory here.");
        }
        _items.EndUpdate();
        var hasPlayer = _map.Sectors.Values.Any(s => s.Markers.Any(m => m.Name == "Player"));
        _key.Text = historyOnly ? "Grid from history" : hasPlayer ? "Blue figure: player   ▲ Cave" : "Player position unavailable";
        _tips.SetToolTip(_key, $"{_key.Text}\nM Mount   D Ship   Gray dot: unclassified equipment\nBases → Show individual buildings to split settlements.\nHover for details · Wheel to zoom · Drag to pan · Home resets · Arrow keys select");
    }

    private void CopyBaseOptionsFrom(TacticalMapPanel other)
    {
        foreach (var kind in Enum.GetValues<BaseKind>()) BaseOption(kind).Checked = other.BaseOption(kind).Checked;
        _individualBuildings.Checked = other._individualBuildings.Checked;
    }

    internal TacticalMapPanel? ExpandedView()
    {
        if (_map == null || _layer == null) return null;
        var view = new TacticalMapPanel(true) { _source = _source, _item = _item, _location = _location, _site = _site };
        view.CopyBaseOptionsFrom(this);
        view.Display(_map, _layer);
        view._grid.CopyViewFrom(_grid);
        return view;
    }

    internal void ApplyView(TacticalMapPanel view)
    {
        if (_map == view._map)
        {
            CopyBaseOptionsFrom(view);
            _grid.CopyViewFrom(view._grid);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _loading?.Cancel();
            _delay.Dispose();
            _baseMenu.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
