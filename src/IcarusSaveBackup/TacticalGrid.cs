using System.Drawing.Drawing2D;

namespace IcarusSaveBackup;

internal sealed class TacticalGrid : Control
{
    private readonly ToolTip _tip = new();
    private TacticalMapData? _map;
    private BiomeLayer? _layer;
    private Bitmap? _image;
    private string? _hover;
    private int _span = 16;
    private int _left, _top;
    private readonly HashSet<BaseKind> _visibleSites = [.. Enum.GetValues<BaseKind>()];
    public string? Selected { get; private set; }
    public event Action? SelectionChanged;

    public TacticalGrid()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(10, 19, 29);
        ForeColor = Color.Gainsboro;
        AccessibleName = "Tactical grid. Arrow keys select a sector. Mouse wheel zooms. Home resets.";
        Cursor = Cursors.Cross;
    }

    private static string Badge(BaseKind kind) => kind switch
    {
        BaseKind.Npc => "N",
        BaseKind.Prebuilt => "S",
        BaseKind.Player => "",
        _ => "?"
    };

    public static string Symbol(BaseKind kind) => "B" + Badge(kind);

    private static string Caption(BaseSite site)
    {
        if (site.Name.Length == 0) return BaseSite.Filter(site.Kind);
        var type = site.Kind == BaseKind.Npc ? "NPC" : "Pre-built";
        return $"{type}/{site.Name}";
    }

    public static string SiteLabel(BaseSite site) => $"{Symbol(site.Kind)} ({Caption(site)})";

    private static Color SiteColor(BaseKind kind) => kind switch
    {
        BaseKind.Npc => Color.Orange,
        BaseKind.Prebuilt => Color.Plum,
        BaseKind.Player => Color.LightGreen,
        _ => Color.Silver
    };

    public bool Shows(BaseSite? site) => site == null || _visibleSites.Contains(site.Kind);

    public void ShowSites(BaseKind kind, bool visible)
    {
        if (visible) _visibleSites.Add(kind);
        else _visibleSites.Remove(kind);
        _hover = null;
        _tip.SetToolTip(this, null);
        Invalidate();
    }

    public void SetMap(TacticalMapData? map, BiomeLayer? layer)
    {
        _image?.Dispose();
        _image = layer?.CreateImage();
        _map = map;
        _layer = layer;
        _tip.SetToolTip(this, null);
        _hover = Selected = null;
        Zoom(16, null);
    }

    private static Point Cell(string square) => new(square[0] - 'A', int.Parse(square.AsSpan(1)) - 1);

    public void SelectSquare(string? square)
    {
        Selected = square;
        if (square != null && !new Rectangle(_left, _top, _span, _span).Contains(Cell(square)))
        {
            Zoom(_span, square);
        }
        Invalidate();
        SelectionChanged?.Invoke();
    }

    private void Zoom(int span, string? around)
    {
        _span = Math.Clamp(span, 4, 16);
        var center = around == null ? new Point(8, 8) : Cell(around);
        _left = Math.Clamp(center.X - _span / 2, 0, 16 - _span);
        _top = Math.Clamp(center.Y - _span / 2, 0, 16 - _span);
        Invalidate();
    }

    private Rectangle Plot
    {
        get
        {
            var margin = Font.Height + 5;
            var side = Math.Max(0, Math.Min(Width, Height) - margin - 4);
            return new Rectangle((Width - side + margin) / 2, (Height - side + margin) / 2, side, side);
        }
    }

    private string? Hit(Point at)
    {
        var box = Plot;
        return _map != null && box.Contains(at)
            ? TacticalMapData.Square(new PointF(_left + (at.X - box.X) * _span / box.Width,
                                               _top + (at.Y - box.Y) * _span / box.Height))
            : null;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Left && Hit(e.Location) is { } square)
        {
            SelectSquare(square);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (Hit(e.Location) is { } square)
        {
            Zoom(e.Delta > 0 ? _span / 2 : _span * 2, square);
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
        }
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_map == null) return;
        var p = Cell(Selected ?? "H8");
        switch (e.KeyCode)
        {
            case Keys.Home: Zoom(16, null); return;
            case Keys.Up: p.Y--; break;
            case Keys.Down: p.Y++; break;
            case Keys.Left: p.X--; break;
            case Keys.Right: p.X++; break;
            default: return;
        }
        if (p.X is >= 0 and < 16 && p.Y is >= 0 and < 16)
        {
            SelectSquare(TacticalMapData.Square(p));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var square = Hit(e.Location);
        if (_hover == square) return;
        _hover = square;
        if (square == null)
        {
            _tip.SetToolTip(this, null);
            return;
        }
        var sector = _map!.Sectors.GetValueOrDefault(square);
        var biome = _layer?.At(square) is { } zone ? $" · {zone} (estimated)" : "";
        var markers = sector == null ? "" : string.Join(", ", sector.Markers.Distinct()
            .Concat(sector.Sites.Where(Shows).OrderBy(s => s.Kind).Select(SiteLabel)));
        var count = sector?.Items.Count(item => Shows(item.Site)) ?? 0;
        _tip.SetToolTip(this, $"{square}{biome} · {count} stacks\n{markers}".TrimEnd());
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var box = Plot;
        if (_map == null || _image == null || box.Width < 32) return;
        var g = e.Graphics;
        var step = box.Width / (float)_span;
        var unit = _image.Width / 16;
        g.DrawImage(_image, box, new Rectangle(_left * unit, _top * unit, _span * unit, _span * unit), GraphicsUnit.Pixel);
        using var faint = new Pen(Color.FromArgb(50, Color.White));
        using var major = new Pen(Color.FromArgb(110, Color.White));
        using var highlight = new Pen(Color.Gold, 2);
        using var label = new Font(Font.FontFamily, Math.Clamp(step * .55f, 8, Font.Height), GraphicsUnit.Pixel);
        using var small = new Font(Font.FontFamily, Math.Max(7, label.Size * .72f), GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var tight = StringFormat.GenericTypographic;
        for (var i = 0; i <= _span; i++)
        {
            var x = box.Left + step * i;
            var y = box.Top + step * i;
            g.DrawLine((_left + i) % 4 == 0 ? major : faint, x, box.Top, x, box.Bottom);
            g.DrawLine((_top + i) % 4 == 0 ? major : faint, box.Left, y, box.Right, y);
            if (i == _span || (step < 11 && i % 2 != 0)) continue;
            g.DrawString(((char)('A' + _left + i)).ToString(), label, Brushes.Gainsboro, x + step / 2, box.Top - Font.Height / 2f - 2, center);
            g.DrawString((_top + i + 1).ToString(), label, Brushes.Gainsboro, box.Left - Font.Height / 2f - 3, y + step / 2, center);
        }

        var state = g.Save();
        g.SetClip(box);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var size = Math.Clamp(step / 8, 1.2f, 4);
        foreach (var cave in _map.Caves)
        {
            var x = box.Left + (cave.Position.X - _left) * step;
            var y = box.Top + (cave.Position.Y - _top) * step;
            if (!box.Contains((int)x, (int)y)) continue;
            g.FillPolygon(Brushes.Ivory, new PointF[] { new(x, y - size), new(x + size, y + size), new(x - size, y + size) });
        }
        g.Restore(state);

        RectangleF BoundsOf(string square)
        {
            var p = Cell(square);
            return new RectangleF(box.X + (p.X - _left) * step, box.Y + (p.Y - _top) * step, step, step);
        }
        foreach (var (square, sector) in _map.Sectors)
        {
            var cell = BoundsOf(square);
            if (!box.Contains((int)(cell.X + step / 2), (int)(cell.Y + step / 2))) continue;
            var sites = sector.Sites.Where(Shows).OrderBy(s => s.Kind).ThenBy(s => s.Name).ToArray();
            if (sites.Length == 0 && sector.Markers.Count == 0 && !sector.Items.Any(item => item.Site == null)) continue;
            var player = sector.Markers.Contains("Player");
            var ship = sector.Markers.Contains("Dropship");
            var actor = player ? "P" : ship ? "D" : sector.Markers.Count > 0 ? "M" : "";
            var actorColor = player ? Color.Aquamarine : ship ? Color.Orange : Color.WhiteSmoke;
            var baseColor = sites.Any(s => s.Kind == BaseKind.Player) ? SiteColor(BaseKind.Player) :
                sites.Length > 0 ? SiteColor(sites[0].Kind) : actorColor;
            using var ink = new SolidBrush(actorColor);
            using var border = new Pen(baseColor);
            cell.Inflate(-1, -1);
            g.FillRectangle(Brushes.Black, cell);
            g.DrawRectangle(border, cell.X, cell.Y, cell.Width, cell.Height);
            var x = cell.X + cell.Width / 2;
            var y = cell.Y + cell.Height / 2;
            if (sites.Length == 0 || (actor.Length > 0 && cell.Width < label.Size * 2))
            {
                var symbol = actor.Length > 0 ? actor : square;
                if (step > (symbol.Length == 1 ? 11 : symbol.Length * label.Size * .7f + 2))
                    g.DrawString(symbol, label, ink, x, y, center);
                continue;
            }

            // One B per sector. The green B also identifies player sites in mixed sectors.
            if (cell.Width < 8) continue;
            var badges = sites.Select(s => s.Kind).Distinct().Where(k => k != BaseKind.Player).ToArray();
            var titleWidth = g.MeasureString(actor + "B", label, PointF.Empty, tight).Width;
            var badgeWidth = small.Size * .85f;
            var showBadges = titleWidth + badges.Length * badgeWidth <= cell.Width - 1;
            var left = x - (titleWidth + (showBadges ? badges.Length * badgeWidth : 0)) / 2;
            var captions = sites.Where(s => s.Name.Length > 0).Select(Caption).ToArray();
            var showNames = label.Height + captions.Length * small.Height <= cell.Height - 2 &&
                captions.All(text => g.MeasureString(text, small).Width <= cell.Width - 2);
            var top = y - (label.Height + (showNames ? captions.Length * small.Height : 0)) / 2f;
            if (actor.Length > 0)
            {
                g.DrawString(actor, label, ink, left, top, tight);
                left += g.MeasureString(actor, label, PointF.Empty, tight).Width;
            }
            ink.Color = baseColor;
            g.DrawString("B", label, ink, left, top, tight);
            if (showBadges)
            {
                left += g.MeasureString("B", label, PointF.Empty, tight).Width;
                foreach (var kind in badges)
                {
                    ink.Color = SiteColor(kind);
                    g.DrawString(Badge(kind), small, ink, left, top, tight);
                    left += badgeWidth;
                }
            }
            if (showNames)
            {
                top += label.Height;
                foreach (var text in captions)
                {
                    g.DrawString(text, small, Brushes.WhiteSmoke, x, top + small.Height / 2f, center);
                    top += small.Height;
                }
            }
        }
        if (Selected != null && new Rectangle(_left, _top, _span, _span).Contains(Cell(Selected)))
        {
            var rect = BoundsOf(Selected);
            g.DrawRectangle(highlight, rect.X, rect.Y, step, step);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _image?.Dispose();
            _tip.Dispose();
        }
        base.Dispose(disposing);
    }
}
