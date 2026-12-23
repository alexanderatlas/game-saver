using System.Drawing.Drawing2D;

namespace IcarusSaveBackup;

internal sealed class TacticalGrid : Control
{
    private readonly ToolTip _tip = new() { InitialDelay = 250, AutoPopDelay = 12000 };
    private readonly List<(RectangleF Bounds, string Square, string Description)> _pins = [];
    private TacticalMapData? _map;
    private BiomeLayer? _layer;
    private Bitmap? _image;
    private string? _hover;
    private int _span = 16;
    private float _left, _top;
    private Point? _press;
    private PointF _panStart;
    private bool _dragging;
    private bool _individualBuildings;
    private RectangleF View => new(_left, _top, _span, _span);
    private readonly HashSet<BaseKind> _visibleSites = [.. Enum.GetValues<BaseKind>()];
    public string? Selected { get; private set; }
    public event Action? SelectionChanged;

    public TacticalGrid()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(10, 19, 29);
        ForeColor = Color.Gainsboro;
        AccessibleName = "Tactical grid. Arrow keys select a sector. Mouse wheel zooms. Drag to pan. Home resets.";
        Cursor = Cursors.Cross;
    }

    public static Color SiteColor(BaseKind kind) => kind switch
    {
        BaseKind.Npc => Color.Orange,
        BaseKind.Prebuilt => Color.Plum,
        BaseKind.Player => Color.LightGreen,
        _ => Color.Silver
    };

    public bool Shows(BaseSite? site) => site == null || _visibleSites.Contains(site.Kind);

    public IEnumerable<TacticalMapData.House> VisibleHouses =>
        _map?.Houses(_individualBuildings).Where(h => Shows(h.Site)) ?? [];

    public void ShowIndividualBuildings(bool show)
    {
        _individualBuildings = show;
        ResetPins();
    }

    public void ShowSites(BaseKind kind, bool visible)
    {
        if (visible) _visibleSites.Add(kind);
        else _visibleSites.Remove(kind);
        ResetPins();
    }

    private void ResetPins()
    {
        _pins.Clear();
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
        Selected = null;
        Zoom(16, null);
    }

    private static Point Cell(string square) => new(square[0] - 'A', int.Parse(square.AsSpan(1)) - 1);

    public void SelectSquare(string? square)
    {
        Selected = square;
        if (square != null && !View.IntersectsWith(new RectangleF(Cell(square), new SizeF(1, 1))))
        {
            Zoom(_span, square);
        }
        Invalidate();
        SelectionChanged?.Invoke();
    }

    private void Zoom(int span, string? around)
    {
        EndDrag();
        _span = Math.Clamp(span, 1, 16);
        var center = around == null ? new Point(8, 8) : Cell(around);
        MoveView(center.X - _span / 2, center.Y - _span / 2);
    }

    private void MoveView(float left, float top)
    {
        _left = Math.Clamp(left, 0, 16 - _span);
        _top = Math.Clamp(top, 0, 16 - _span);
        ResetPins();
    }

    public void CopyViewFrom(TacticalGrid other)
    {
        EndDrag();
        _span = other._span;
        MoveView(other._left, other._top);
        Selected = other.Selected;
        SelectionChanged?.Invoke();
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
        if (_map == null || !box.Contains(at)) return null;
        // A house can straddle a grid line. Select the sector that owns the marker.
        for (var i = _pins.Count - 1; i >= 0; i--)
            if (_pins[i].Bounds.Contains(at)) return _pins[i].Square;
        var units = (float)_span / box.Width;
        return TacticalMapData.Square(new PointF(_left + (at.X - box.X) * units,
                                                _top + (at.Y - box.Y) * units));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left || Hit(e.Location) is not { } square) return;
        if (_span == 16)
        {
            SelectSquare(square);
            return;
        }
        _press = e.Location;
        _panStart = new PointF(_left, _top);
        Capture = true;
    }

    private void EndDrag()
    {
        if (_press == null) return;
        _press = null;
        _dragging = false;
        Cursor = Cursors.Cross;
        Capture = false;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture) EndDrag();
        base.OnMouseCaptureChanged(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || _press is not { } start) return;
        var click = !_dragging && Plot.Contains(e.Location);
        EndDrag();
        if (click && Hit(start) is { } square) SelectSquare(square);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (Hit(e.Location) is { } square)
        {
            if (_press == null && (e.Delta < 0 || _span > 1))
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

    private string? DescriptionAt(Point at)
    {
        var square = Hit(at);
        if (square == null) return null;
        // Overlapping markers (especially the player at home) must both be discoverable.
        var pins = _pins.Where(p => p.Bounds.Contains(at)).Reverse().ToArray();
        if (pins.Length > 0)
        {
            var details = string.Join("\n\n", pins.Take(2).Select(p => p.Description));
            return pins.Length > 2 ? $"{details}\n\n+{pins.Length - 2} more · Zoom in or click for details." : details;
        }
        var sector = _map!.Sectors.GetValueOrDefault(square);
        var biome = _layer?.At(square) is { } zone ? $" · {zone} (estimated)" : "";
        var markers = sector == null ? "" : string.Join(", ", sector.Markers.Select(m => m.Name).Distinct()
            .Concat(sector.Sites.Where(Shows).OrderBy(s => s.Kind).Select(s => s.Label)));
        var count = sector?.Items.Count(item => Shows(item.Site)) ?? 0;
        return $"{square}{biome} · {count} stacks\n{markers}".TrimEnd();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_press is { } start)
        {
            var dx = e.X - start.X;
            var dy = e.Y - start.Y;
            var threshold = SystemInformation.DragSize;
            if (!_dragging && Math.Abs(dx) < threshold.Width && Math.Abs(dy) < threshold.Height) return;
            _dragging = true;
            Cursor = Cursors.SizeAll;
            var units = (float)_span / Math.Max(1, Plot.Width);
            MoveView(_panStart.X - dx * units, _panStart.Y - dy * units);
            return;
        }
        var text = DescriptionAt(e.Location);
        if (text == _hover) return;
        _hover = text;
        _tip.SetToolTip(this, text);
    }

    private static void DrawHouse(Graphics g, RectangleF bounds, Color color)
    {
        var x = bounds.X;
        var y = bounds.Y;
        var side = bounds.Width;
        PointF At(float u, float v) => new(x + side * u, y + side * v);
        PointF[] outline = [At(0, .46f), At(.5f, 0), At(1, .46f), At(.86f, .46f),
            At(.86f, 1), At(.14f, 1), At(.14f, .46f)];
        using var fill = new SolidBrush(color);
        using var edge = new Pen(Color.Black, Math.Max(1, side / 10)) { LineJoin = LineJoin.Round };
        g.FillPolygon(fill, outline);
        g.DrawPolygon(edge, outline);
        g.FillRectangle(Brushes.Black, x + side * .39f, y + side * .58f, side * .22f, side * .42f);
    }

    private static void DrawPlayer(Graphics g, RectangleF bounds, TacticalMapData.PlayerModel model)
    {
        var side = bounds.Width;
        PointF At(float u, float v) => new(bounds.X + side * u, bounds.Y + side * v);
        using var person = new GraphicsPath(FillMode.Winding);
        if (model == TacticalMapData.PlayerModel.Unknown)
        {
            // A head-and-shoulders silhouette when the save has no unambiguous model.
            person.AddEllipse(bounds.X + .32f * side, bounds.Y + .08f * side, .36f * side, .36f * side);
            person.AddArc(bounds.X + .12f * side, bounds.Y + .50f * side, .76f * side, .64f * side, 180, 180);
            person.CloseFigure();
        }
        else
        {
            person.AddEllipse(bounds.X + .38f * side, bounds.Y, .24f * side, .24f * side);
            var female = model == TacticalMapData.PlayerModel.Female;
            var shoulder = female ? .36f : .27f;
            var hip = female ? .18f : .34f;
            var hem = female ? .74f : .60f;
            PointF[] body = [
                At(shoulder, .29f), At(1 - shoulder, .29f), At(.83f, .59f), At(.73f, .63f),
                At(.63f, .45f), At(1 - hip, hem), At(.66f, hem), At(.66f, 1),
                At(.54f, 1), At(.54f, hem), At(.46f, hem), At(.46f, 1),
                At(.34f, 1), At(.34f, hem), At(hip, hem), At(.37f, .45f),
                At(.27f, .63f), At(.17f, .59f)
            ];
            person.AddPolygon(body);
        }
        using var outline = new Pen(Color.Black, side * .14f) { LineJoin = LineJoin.Round };
        g.DrawPath(outline, person);
        g.FillPath(Brushes.DeepSkyBlue, person);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        _pins.Clear();
        var box = Plot;
        if (_map == null || _image == null || box.Width < 32) return;
        var g = e.Graphics;
        var step = box.Width / (float)_span;
        var unit = _image.Width / 16;
        var view = View;
        g.DrawImage(_image, (RectangleF)box, new RectangleF(_left * unit, _top * unit, _span * unit, _span * unit), GraphicsUnit.Pixel);
        using var faint = new Pen(Color.FromArgb(50, Color.White));
        using var major = new Pen(Color.FromArgb(110, Color.White));
        using var highlight = new Pen(Color.Gold, 2);
        using var label = new Font(Font.FontFamily, Math.Clamp(step * .55f, 8, Font.Height), GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        for (var i = 0; i <= 16; i++)
        {
            var x = box.Left + (i - _left) * step;
            var y = box.Top + (i - _top) * step;
            var line = i % 4 == 0 ? major : faint;
            if (i >= view.Left && i <= view.Right) g.DrawLine(line, x, box.Top, x, box.Bottom);
            if (i >= view.Top && i <= view.Bottom) g.DrawLine(line, box.Left, y, box.Right, y);
            if (i == 16 || (step < 11 && i % 2 != 0)) continue;

            // Center edge labels over the visible part of a partially panned sector.
            var left = Math.Max(x, box.Left);
            var right = Math.Min(x + step, box.Right);
            var top = Math.Max(y, box.Top);
            var bottom = Math.Min(y + step, box.Bottom);
            if (right - left >= label.Size)
                g.DrawString(((char)('A' + i)).ToString(), label, Brushes.Gainsboro, (left + right) / 2, box.Top - Font.Height / 2f - 2, center);
            if (bottom - top >= label.Size)
                g.DrawString((i + 1).ToString(), label, Brushes.Gainsboro, box.Left - Font.Height / 2f - 3, (top + bottom) / 2, center);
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
        if (Selected != null)
        {
            var p = Cell(Selected);
            g.DrawRectangle(highlight, box.X + (p.X - _left) * step, box.Y + (p.Y - _top) * step, step, step);
        }

        RectangleF Pin(PointF at, float side, string description, bool player = false)
        {
            // Keep the icon visible at the outer edge when zoomed to one sector.
            side = Math.Min(side, box.Width);
            var x = Math.Clamp(box.Left + (at.X - _left) * step, box.Left + side / 2, box.Right - side / 2);
            var y = Math.Clamp(box.Top + (at.Y - _top) * step, box.Top + side / 2, box.Bottom - side / 2);
            // Stand on the location instead of covering the house when the player is at home.
            if (player && _pins.Any(pin => pin.Bounds.Contains(x, y)))
                y = Math.Max(box.Top + side / 2, y - side / 2 + 1);
            var bounds = new RectangleF(x - side / 2, y - side / 2, side, side);
            _pins.Add((bounds, TacticalMapData.Square(at), description));
            return bounds;
        }

        var sectors = _map.Sectors.Values;
        var markers = sectors.SelectMany(s => s.Markers).Where(m => view.Contains(m.Position)).ToList();
        foreach (var marker in markers.Where(m => m.Name != "Player"))
        {
            var rect = Pin(marker.Position, label.Height, marker.Name);
            g.FillEllipse(Brushes.Black, rect);
            var ship = marker.Name == "Dropship";
            g.DrawString(ship ? "D" : "M", label, ship ? Brushes.Orange : Brushes.WhiteSmoke, rect, center);
        }

        var scale = DeviceDpi / 96f;
        var side = Math.Clamp(step * .55f, 10 * scale, 21 * scale);
        foreach (var house in VisibleHouses.Where(h => view.Contains(h.Position)).OrderByDescending(h => h.Site.Kind))
        {
            if (house.Site.Kind == BaseKind.Unknown)
            {
                var dot = Pin(house.Position, side * .38f, house.Description);
                g.FillEllipse(Brushes.Silver, dot);
                g.DrawEllipse(Pens.Black, dot);
            }
            else
            {
                DrawHouse(g, Pin(house.Position, side, house.Description), SiteColor(house.Site.Kind));
            }
        }
        foreach (var player in markers.Where(m => m.Name == "Player"))
        {
            var text = $"Player · {TacticalMapData.Square(player.Position)}";
            if (player.Model != TacticalMapData.PlayerModel.Unknown) text += $"\n{player.Model} character model";
            DrawPlayer(g, Pin(player.Position, Math.Max(16 * scale, side * 1.25f), text, player: true), player.Model);
        }
        g.Restore(state);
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
