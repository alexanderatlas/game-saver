using System.Drawing.Drawing2D;

namespace IcarusSaveBackup;

public static class ItemIcons
{
    public const int Size = 28;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Bitmap> Owned = new(StringComparer.OrdinalIgnoreCase);
    private static ImageList? _images;

    public static void Bind(ListView list)
    {
        lock (Gate)
        {
            _images ??= NewList();
            list.SmallImageList = _images;
        }
    }

    public static string Ensure(string name, string kind)
    {
        var key = ItemCategory.Of(name, kind);
        lock (Gate)
        {
            _images ??= NewList();
            if (!_images.Images.ContainsKey(key))
            {
                var bitmap = Draw(key);
                Owned[key] = bitmap;
                _images.Images.Add(key, bitmap);
            }
        }

        return key;
    }

    private static ImageList NewList() => new()
    {
        ColorDepth = ColorDepth.Depth32Bit,
        ImageSize = new Size(Size, Size)
    };

    private static Bitmap Draw(string category)
    {
        var bmp = new Bitmap(Size, Size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.Clear(Color.Transparent);
        Disc(g);
        DrawObject(g, category);
        return bmp;
    }

    private static void Disc(Graphics g)
    {
        var box = new RectangleF(1.2f, 1.2f, Size - 2.4f, Size - 2.4f);
        using var fill = new SolidBrush(Color.White);
        g.FillEllipse(fill, box);
        using var rim = new Pen(Color.FromArgb(210, 214, 220), 1f);
        g.DrawEllipse(rim, box);
    }

    private static void DrawObject(Graphics g, string category)
    {
        switch (category)
        {
            case ItemCategory.Food:
                FillEllipse(g, 7.2f, 8.4f, 13.6f, 13.2f, Color.FromArgb(196, 46, 42), Color.FromArgb(128, 22, 22));
                FillEllipse(g, 9.4f, 10.2f, 4.6f, 3.6f, Color.FromArgb(90, 255, 210, 180), Color.FromArgb(10, 255, 210, 180));
                FillPoly(g, [P(13.8f, 8.8f), P(17.8f, 5.4f), P(20.2f, 7.6f), P(16.2f, 10.2f)], Color.FromArgb(52, 148, 52), Color.FromArgb(28, 96, 32));
                Stroke(g, Color.FromArgb(92, 52, 24), 1.6f, P(14, 8.8f), P(14.6f, 5.2f));
                break;
            case ItemCategory.Drink:
                FillPoly(g, [
                    P(14f, 4.2f), P(17.4f, 8.6f), P(21.2f, 14.8f), P(20.2f, 20.2f),
                    P(14f, 23.2f), P(7.8f, 20.2f), P(6.8f, 14.8f), P(10.6f, 8.6f)
                ], Color.FromArgb(56, 176, 236), Color.FromArgb(12, 72, 156));
                FillEllipse(g, 7.8f, 13.2f, 12.4f, 10.2f, Color.FromArgb(48, 164, 228), Color.FromArgb(16, 80, 164));
                FillEllipse(g, 10.2f, 12.4f, 4.0f, 6.4f, Color.FromArgb(190, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
                break;
            case ItemCategory.Medical:
                FillRound(g, 6.6f, 6.6f, 14.8f, 14.8f, 2.4f, Color.FromArgb(248, 248, 250), Color.FromArgb(198, 198, 204));
                FillRound(g, 12.4f, 8.2f, 3.2f, 11.6f, 0.8f, Color.FromArgb(204, 36, 44), Color.FromArgb(148, 16, 24));
                FillRound(g, 8.2f, 12.4f, 11.6f, 3.2f, 0.8f, Color.FromArgb(204, 36, 44), Color.FromArgb(148, 16, 24));
                break;
            case ItemCategory.Ore:
                FillEllipse(g, 6.2f, 10.4f, 16.0f, 12.0f, Color.FromArgb(156, 148, 136), Color.FromArgb(84, 78, 68));
                FillEllipse(g, 12.2f, 6.8f, 9.6f, 9.0f, Color.FromArgb(176, 168, 156), Color.FromArgb(108, 100, 90));
                FillEllipse(g, 5.6f, 12.8f, 8.8f, 8.4f, Color.FromArgb(132, 124, 114), Color.FromArgb(72, 66, 58));
                Stroke(g, Color.FromArgb(72, 66, 58), 1.1f, P(10.4f, 13.2f), P(13.8f, 17.4f), P(18.6f, 15.6f));
                FillEllipse(g, 10.0f, 10.8f, 3.8f, 2.6f, Color.FromArgb(110, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
                break;
            case ItemCategory.Resource:
                FillRound(g, 6.8f, 10.4f, 14.6f, 8.8f, 1.6f, Color.FromArgb(164, 106, 48), Color.FromArgb(108, 64, 24));
                FillEllipse(g, 5.6f, 10.4f, 3.4f, 8.8f, Color.FromArgb(210, 168, 104), Color.FromArgb(148, 96, 44));
                using (var ring = new Pen(Color.FromArgb(128, 72, 28), 1.1f))
                {
                    g.DrawEllipse(ring, 6.2f, 11.6f, 2.2f, 6.4f);
                    g.DrawEllipse(ring, 6.6f, 12.8f, 1.4f, 4.2f);
                }
                Stroke(g, Color.FromArgb(90, 48, 16), 1f, P(10.2f, 11.2f), P(19.8f, 11.2f));
                Stroke(g, Color.FromArgb(90, 48, 16), 1f, P(10.4f, 14.6f), P(20.2f, 14.6f));
                break;
            case ItemCategory.Tool:
            {
                var tool = g.Save();
                g.TranslateTransform(14f, 14.2f);
                g.RotateTransform(-28f);
                FillRound(g, -2.1f, -1.2f, 4.2f, 12.8f, 1.5f, Color.FromArgb(164, 104, 48), Color.FromArgb(96, 56, 22));
                FillRound(g, -1.4f, 0.4f, 2.8f, 10.4f, 1.1f, Color.FromArgb(196, 140, 72), Color.FromArgb(128, 76, 32));
                FillRound(g, -9.6f, -9.0f, 19.4f, 6.4f, 1.2f, Color.FromArgb(188, 196, 204), Color.FromArgb(104, 112, 122));
                FillRound(g, -10.2f, -10.0f, 5.0f, 8.4f, 1.1f, Color.FromArgb(228, 232, 238), Color.FromArgb(148, 156, 166));
                FillPoly(g, [
                    P(6.2f, -8.8f), P(11.0f, -9.8f), P(11.4f, -7.0f), P(8.0f, -5.6f),
                    P(11.2f, -1.6f), P(9.2f, -0.4f), P(5.6f, -5.2f)
                ], Color.FromArgb(168, 176, 186), Color.FromArgb(92, 100, 110));
                FillRound(g, -4.6f, -7.6f, 8.6f, 2.4f, 0.8f, Color.FromArgb(246, 248, 252), Color.FromArgb(176, 184, 194));
                g.Restore(tool);
                break;
            }
            case ItemCategory.Weapon:
            {
                var weapon = g.Save();
                g.TranslateTransform(14f, 14f);
                g.RotateTransform(-22f);
                FillPoly(g, [
                    P(-2.6f, -11.2f), P(0f, -12.4f), P(2.6f, -11.2f),
                    P(2.1f, 4.0f), P(0f, 5.2f), P(-2.1f, 4.0f)
                ], Color.FromArgb(214, 220, 230), Color.FromArgb(112, 122, 136));
                FillPoly(g, [P(0f, -11.6f), P(1.2f, -10.4f), P(1.0f, 3.8f), P(0f, 4.6f)], Color.FromArgb(246, 248, 252), Color.FromArgb(176, 184, 196));
                FillRound(g, -6.4f, 3.4f, 12.8f, 2.6f, 0.9f, Color.FromArgb(196, 148, 64), Color.FromArgb(128, 88, 28));
                FillRound(g, -1.7f, 5.6f, 3.4f, 5.4f, 0.8f, Color.FromArgb(156, 98, 44), Color.FromArgb(96, 56, 22));
                FillEllipse(g, -2.6f, 9.8f, 5.2f, 4.6f, Color.FromArgb(188, 196, 206), Color.FromArgb(108, 116, 128));
                g.Restore(weapon);
                break;
            }
            case ItemCategory.Ammo:
                Stroke(g, Color.FromArgb(164, 108, 48), 2.2f, P(8.2f, 20.2f), P(18.6f, 8.4f));
                FillPoly(g, [P(18.2f, 8.8f), P(22.6f, 5.2f), P(21.4f, 10.2f)], Color.FromArgb(196, 204, 212), Color.FromArgb(120, 128, 140));
                FillPoly(g, [P(8.6f, 18.4f), P(6.2f, 22.4f), P(9.8f, 21.2f)], Color.FromArgb(72, 140, 72), Color.FromArgb(36, 92, 40));
                FillPoly(g, [P(9.8f, 17.2f), P(7.4f, 16.2f), P(10.6f, 19.6f)], Color.FromArgb(92, 160, 84), Color.FromArgb(44, 108, 48));
                break;
            case ItemCategory.Attachment:
                FillEllipse(g, 6.8f, 6.8f, 14.4f, 14.4f, Color.FromArgb(176, 188, 196), Color.FromArgb(92, 104, 112));
                FillEllipse(g, 9.6f, 9.6f, 8.8f, 8.8f, Color.FromArgb(48, 64, 72), Color.FromArgb(28, 40, 48));
                FillRound(g, 12.6f, 8.4f, 2.8f, 11.2f, 0.8f, Color.FromArgb(236, 240, 244), Color.FromArgb(176, 184, 192));
                FillRound(g, 8.4f, 12.6f, 11.2f, 2.8f, 0.8f, Color.FromArgb(236, 240, 244), Color.FromArgb(176, 184, 192));
                break;
            case ItemCategory.Alteration:
                FillPoly(g, [P(14, 5.2f), P(22.2f, 10.2f), P(19.6f, 20.6f), P(8.4f, 20.6f), P(5.8f, 10.2f)], Color.FromArgb(188, 124, 236), Color.FromArgb(96, 48, 164));
                FillPoly(g, [P(14, 5.2f), P(22.2f, 10.2f), P(14, 12.6f)], Color.FromArgb(236, 214, 255), Color.FromArgb(176, 132, 220));
                FillPoly(g, [P(14, 12.6f), P(22.2f, 10.2f), P(19.6f, 20.6f)], Color.FromArgb(124, 64, 184), Color.FromArgb(72, 32, 128));
                FillEllipse(g, 11.6f, 8.8f, 3.4f, 2.6f, Color.FromArgb(200, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
                break;
            case ItemCategory.Armor:
                FillEllipse(g, 6.6f, 5.0f, 14.8f, 13.2f, Color.FromArgb(204, 210, 220), Color.FromArgb(108, 116, 128));
                FillRound(g, 6.6f, 11.6f, 14.8f, 9.8f, 4.4f, Color.FromArgb(168, 176, 188), Color.FromArgb(80, 88, 100));
                FillEllipse(g, 5.0f, 14.2f, 5.4f, 7.0f, Color.FromArgb(156, 164, 176), Color.FromArgb(76, 84, 96));
                FillEllipse(g, 17.6f, 14.2f, 5.4f, 7.0f, Color.FromArgb(156, 164, 176), Color.FromArgb(76, 84, 96));
                FillRound(g, 9.6f, 11.6f, 8.8f, 2.4f, 0.8f, Color.FromArgb(28, 32, 40), Color.FromArgb(16, 18, 22));
                FillRound(g, 13.1f, 12.8f, 1.8f, 5.2f, 0.6f, Color.FromArgb(196, 204, 214), Color.FromArgb(120, 128, 140));
                FillEllipse(g, 9.0f, 6.8f, 5.4f, 3.6f, Color.FromArgb(150, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
                break;
            case ItemCategory.Building:
                FillPoly(g, [P(14, 5.2f), P(23.4f, 13.2f), P(4.6f, 13.2f)], Color.FromArgb(176, 64, 48), Color.FromArgb(120, 36, 28));
                FillRound(g, 7.6f, 12.8f, 12.8f, 10.2f, 0.6f, Color.FromArgb(228, 204, 156), Color.FromArgb(176, 140, 88));
                FillRound(g, 12.2f, 16.4f, 3.6f, 6.4f, 0.4f, Color.FromArgb(112, 68, 32), Color.FromArgb(72, 40, 16));
                FillRound(g, 8.8f, 15.4f, 2.8f, 2.8f, 0.4f, Color.FromArgb(132, 188, 220), Color.FromArgb(64, 112, 148));
                break;
            case ItemCategory.Deployable:
                FillRound(g, 6.4f, 11.4f, 15.2f, 10.6f, 1.4f, Color.FromArgb(164, 108, 52), Color.FromArgb(108, 64, 24));
                FillRound(g, 6.2f, 8.2f, 15.6f, 5.2f, 1.6f, Color.FromArgb(188, 128, 64), Color.FromArgb(128, 80, 32));
                FillRound(g, 12.4f, 12.6f, 3.2f, 4.4f, 0.8f, Color.FromArgb(212, 176, 72), Color.FromArgb(148, 112, 32));
                Stroke(g, Color.FromArgb(92, 52, 16), 1.1f, P(6.8f, 13.6f), P(21.2f, 13.6f));
                break;
            case ItemCategory.Seed:
                FillEllipse(g, 7.4f, 16.8f, 13.2f, 6.2f, Color.FromArgb(132, 92, 44), Color.FromArgb(84, 56, 24));
                Stroke(g, Color.FromArgb(48, 120, 48), 2f, P(14, 18.4f), P(14, 10.2f));
                FillPoly(g, [P(14, 11.6f), P(8.2f, 7.4f), P(9.6f, 6.2f), P(14, 9.2f)], Color.FromArgb(84, 176, 64), Color.FromArgb(40, 112, 36));
                FillPoly(g, [P(14, 11.2f), P(19.8f, 6.6f), P(21.2f, 8f), P(14.4f, 13.2f)], Color.FromArgb(104, 196, 76), Color.FromArgb(48, 124, 40));
                break;
            case ItemCategory.Fish:
                FillEllipse(g, 5.6f, 9.4f, 14.8f, 9.2f, Color.FromArgb(92, 188, 204), Color.FromArgb(28, 104, 132));
                FillPoly(g, [P(19.2f, 14f), P(24.4f, 8.8f), P(24.4f, 19.2f)], Color.FromArgb(48, 132, 156), Color.FromArgb(20, 80, 104));
                FillPoly(g, [P(12.4f, 9.6f), P(15.6f, 6.4f), P(16.8f, 10.2f)], Color.FromArgb(64, 148, 168), Color.FromArgb(28, 96, 120));
                FillEllipse(g, 8.2f, 12.2f, 2.4f, 2.4f, Color.FromArgb(24, 32, 40), Color.FromArgb(24, 32, 40));
                FillEllipse(g, 8.6f, 12.5f, 1f, 1f, Color.FromArgb(240, 248, 255), Color.FromArgb(240, 248, 255));
                break;
            case ItemCategory.Animal:
                FillEllipse(g, 7.4f, 9.6f, 13.2f, 12.2f, Color.FromArgb(156, 104, 56), Color.FromArgb(96, 60, 28));
                FillEllipse(g, 6.4f, 6.4f, 5.2f, 5.6f, Color.FromArgb(140, 92, 48), Color.FromArgb(88, 52, 24));
                FillEllipse(g, 16.4f, 6.4f, 5.2f, 5.6f, Color.FromArgb(140, 92, 48), Color.FromArgb(88, 52, 24));
                FillEllipse(g, 10.6f, 13.6f, 6.8f, 5.4f, Color.FromArgb(196, 148, 96), Color.FromArgb(148, 100, 56));
                FillEllipse(g, 11.2f, 12.2f, 2f, 2.2f, Color.FromArgb(28, 22, 16), Color.FromArgb(28, 22, 16));
                FillEllipse(g, 15.0f, 12.2f, 2f, 2.2f, Color.FromArgb(28, 22, 16), Color.FromArgb(28, 22, 16));
                break;
            case ItemCategory.Pouch:
                FillRound(g, 7.0f, 11.2f, 14.0f, 11.4f, 2.2f, Color.FromArgb(196, 148, 72), Color.FromArgb(132, 88, 32));
                FillPoly(g, [P(8.2f, 12.2f), P(10.2f, 6.8f), P(17.8f, 6.8f), P(19.8f, 12.2f)], Color.FromArgb(176, 124, 56), Color.FromArgb(120, 76, 28));
                Stroke(g, Color.FromArgb(92, 56, 16), 1.4f, P(10.4f, 7.2f), P(17.6f, 7.2f));
                FillEllipse(g, 12.6f, 13.6f, 2.8f, 2.8f, Color.FromArgb(92, 56, 20), Color.FromArgb(64, 36, 12));
                break;
            default:
                FillRound(g, 7.2f, 7.2f, 13.6f, 13.6f, 1.6f, Color.FromArgb(188, 196, 204), Color.FromArgb(112, 120, 128));
                Stroke(g, Color.FromArgb(88, 96, 104), 1.1f, P(7.4f, 11.6f), P(20.6f, 11.6f));
                Stroke(g, Color.FromArgb(88, 96, 104), 1.1f, P(14, 7.4f), P(14, 20.6f));
                break;
        }
    }

    private static void FillEllipse(Graphics g, float x, float y, float w, float h, Color top, Color bottom)
    {
        var box = new RectangleF(x, y, w, h);
        using var brush = new LinearGradientBrush(box, top, bottom, 125f);
        g.FillEllipse(brush, box);
    }

    private static void FillPoly(Graphics g, PointF[] points, Color top, Color bottom)
    {
        var bounds = Bounds(points);
        using var path = new GraphicsPath();
        path.AddPolygon(points);
        using var brush = new LinearGradientBrush(bounds, top, bottom, 125f);
        g.FillPath(brush, path);
    }

    private static void FillRound(Graphics g, float x, float y, float w, float h, float r, Color top, Color bottom, float angle = 125f)
    {
        var box = new RectangleF(x, y, w, h);
        using var path = Round(box, r);
        using var brush = new LinearGradientBrush(box, top, bottom, angle);
        g.FillPath(brush, path);
    }

    private static void Stroke(Graphics g, Color color, float width, params PointF[] points)
    {
        using var pen = new Pen(color, width)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        if (points.Length == 2)
        {
            g.DrawLine(pen, points[0], points[1]);
            return;
        }

        g.DrawLines(pen, points);
    }

    private static GraphicsPath Round(RectangleF box, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(box.Width, box.Height));
        path.AddArc(box.X, box.Y, d, d, 180, 90);
        path.AddArc(box.Right - d, box.Y, d, d, 270, 90);
        path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
        path.AddArc(box.X, box.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static RectangleF Bounds(PointF[] points)
    {
        var minX = points.Min(p => p.X);
        var minY = points.Min(p => p.Y);
        var maxX = points.Max(p => p.X);
        var maxY = points.Max(p => p.Y);
        return new RectangleF(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
    }

    private static PointF P(float x, float y) => new(x, y);
}
