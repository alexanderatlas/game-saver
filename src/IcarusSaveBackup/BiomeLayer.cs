using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace IcarusSaveBackup;

// Cave class codes are samples, not verified biome boundaries. Leave unsampled areas dark.
internal sealed class BiomeLayer
{
    private const int Cell = 20;
    private const int Side = 16 * Cell;
    private readonly int[] _pixels = new int[Side * Side];
    private readonly string?[,] _zones = new string?[16, 16];
    public static readonly Color Background = Color.FromArgb(11, 24, 36);

    public static Color Tint(string? zone) => zone switch
    {
        "Volcanic" or "Lava" => Color.FromArgb(248, 85, 46),
        "Swamp" => Color.FromArgb(57, 186, 101),
        "Grasslands" => Color.FromArgb(196, 202, 77),
        "Forest" => Color.FromArgb(22, 148, 139),
        "Arctic" => Color.FromArgb(93, 201, 251),
        "Tundra" => Color.FromArgb(145, 132, 226),
        "Desert" => Color.FromArgb(250, 165, 62),
        "Canyon" => Color.FromArgb(192, 104, 56),
        "Riverlands" => Color.FromArgb(88, 172, 170),
        "Ashlands" => Color.FromArgb(160, 137, 131),
        _ => Color.SlateGray
    };

    public string? At(string square) => _zones[square[0] - 'A', int.Parse(square.AsSpan(1)) - 1];

    public BiomeLayer(IReadOnlyList<TacticalMapData.Cave> caves, CancellationToken token)
    {
        var samples = caves.Where(c => c.Biome != null).GroupBy(c => c.Biome!)
            .Select(g => (Name: g.Key, Color: Tint(g.Key), Weight: Weights(g, token))).ToArray();
        for (var i = 0; i < _pixels.Length; i++)
        {
            if (i % Side == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            float peak = 0, total = 0, r = 0, g = 0, b = 0;
            string? best = null;
            foreach (var (name, color, weights) in samples)
            {
                var value = weights[i];
                if (value > peak)
                {
                    peak = value;
                    best = name;
                }
                var weight = value * value;
                total += weight;
                r += weight * color.R;
                g += weight * color.G;
                b += weight * color.B;
            }
            int x = i % Side, y = i / Side;
            if (peak > .09f && x % Cell == Cell / 2 && y % Cell == Cell / 2)
            {
                _zones[x / Cell, y / Cell] = best;
            }
            if (total == 0)
            {
                _pixels[i] = Background.ToArgb();
                continue;
            }
            var opacity = .68f * (1 - MathF.Exp(-4.5f * peak));
            int Blend(float channel, int bg) => (int)(bg * (1 - opacity) + channel / total * opacity);
            _pixels[i] = Color.FromArgb(Blend(r, Background.R), Blend(g, Background.G), Blend(b, Background.B)).ToArgb();
        }
    }

    private static float[] Weights(IEnumerable<TacticalMapData.Cave> caves, CancellationToken token)
    {
        var weights = new float[Side * Side];
        foreach (var cave in caves)
        {
            token.ThrowIfCancellationRequested();
            var cx = cave.Position.X * Cell;
            var cy = cave.Position.Y * Cell;
            const int radius = 2 * Cell;
            for (var y = Math.Max(0, (int)cy - radius); y < Math.Min(Side, cy + radius); y++)
            for (var x = Math.Max(0, (int)cx - radius); x < Math.Min(Side, cx + radius); x++)
            {
                var dx = (x + .5f - cx) / Cell;
                var dy = (y + .5f - cy) / Cell;
                var distance = dx * dx + dy * dy;
                if (distance < 3.4f)
                {
                    weights[y * Side + x] += MathF.Exp(-1.85f * distance) * (1 - distance / 3.4f);
                }
            }
        }
        return weights;
    }

    public Bitmap CreateImage()
    {
        var image = new Bitmap(Side, Side, PixelFormat.Format32bppArgb);
        var bits = image.LockBits(new Rectangle(0, 0, Side, Side), ImageLockMode.WriteOnly, image.PixelFormat);
        try
        {
            Marshal.Copy(_pixels, 0, bits.Scan0, _pixels.Length);
        }
        finally
        {
            image.UnlockBits(bits);
        }
        return image;
    }
}
