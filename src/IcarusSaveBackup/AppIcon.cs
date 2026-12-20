using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace IcarusSaveBackup;

public static class AppIcon
{
    private static readonly Lazy<Icon> App = new(Load);
    private static readonly Lazy<Icon> Tray = new(() => new Icon(App.Value, 16, 16));
    private static readonly Lazy<Icon> HeldTray = new(() => WithHoldBadge(Small));

    public static Icon Current => App.Value;
    public static Icon Small => Tray.Value;
    public static Icon TrayIcon(bool held) => held ? HeldTray.Value : Small;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

    private static Icon Load()
    {
        var assembly = typeof(AppIcon).Assembly;
        using var stream = assembly.GetManifestResourceStream("IcarusSaveBackup.Assets.app.ico");
        if (stream is null)
        {
            return SystemIcons.Application;
        }

        return new Icon(stream);
    }

    private static Icon WithHoldBadge(Icon source)
    {
        using var bmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bmp))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);
            using var src = source.ToBitmap();
            graphics.DrawImage(src, 0, 0, 16, 16);
            using var dim = new SolidBrush(Color.FromArgb(150, 24, 20, 20));
            graphics.FillRectangle(dim, 0, 0, 16, 16);
            using var bar = new SolidBrush(Color.FromArgb(255, 232, 72, 72));
            graphics.FillRectangle(bar, 4, 3, 3, 10);
            graphics.FillRectangle(bar, 9, 3, 3, 10);
        }

        var handle = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }
}
