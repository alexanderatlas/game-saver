using System.Runtime.InteropServices;

namespace IcarusSaveBackup;

public sealed class AutosaveOverlay : Form
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpHideWindow = 0x0080;
    private static readonly IntPtr HwndTopmost = new(-1);
    private bool _held;
    private string _prospect = "—";
    private string _lastSave = "No zip";
    private string _warning = "";

    public AutosaveOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ControlBox = false;
        Opacity = 0.92;
        Font = new Font("Segoe UI", 8.25f, FontStyle.Bold);
        ApplyStatus(held: false);
        ClientSize = new Size(200, 26);
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
    }

    public void SetContent(bool held, string prospect, string lastSave, string? warning = null)
    {
        var nextProspect = string.IsNullOrWhiteSpace(prospect) ? "—" : prospect;
        var nextLast = string.IsNullOrWhiteSpace(lastSave) ? "No zip" : lastSave;
        var nextWarning = string.IsNullOrWhiteSpace(warning) ? "" : warning.Trim();
        if (_held == held && _prospect == nextProspect && _lastSave == nextLast && _warning == nextWarning)
        {
            return;
        }

        _prospect = nextProspect;
        _lastSave = nextLast;
        _warning = nextWarning;
        ApplyStatus(held);
        Invalidate();
    }

    private string LineText =>
        $"{(_held ? "Hold" : "Saving")} · {_prospect} · {_lastSave}";

    private bool HasWarning => !string.IsNullOrEmpty(_warning);

    private void ApplyStatus(bool held)
    {
        _held = held;
        BackColor = HasWarning
            ? Color.FromArgb(72, 28, 12)
            : held ? Color.FromArgb(48, 16, 18) : Color.FromArgb(16, 22, 18);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOPMOST = 0x00000008;
            const int WS_EX_TRANSPARENT = 0x00000020;
            const int WS_EX_TOOLWINDOW = 0x00000080;
            const int WS_EX_NOACTIVATE = 0x08000000;
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public void MoveOver(Rectangle game)
    {
        var screen = Screen.FromRectangle(game).Bounds;
        var maxWidth = Math.Max(140, Math.Min(game.Width, screen.Width) - 32);
        FitTo(maxWidth);

        var y = game.Top + 12;
        SetWindowPos(Handle, HwndTopmost, game.Right - 160, y, Width, Height, SwpNoActivate | SwpShowWindow);

        if (!GetWindowRect(Handle, out var placed))
        {
            return;
        }

        var width = placed.Right - placed.Left;
        var height = placed.Bottom - placed.Top;
        if (width > maxWidth && width > 0)
        {
            ClientSize = new Size(
                Math.Max(120, (int)(ClientSize.Width * (maxWidth / (float)width))),
                HasWarning ? 46 : 26);
            SetWindowPos(Handle, HwndTopmost, placed.Left, placed.Top, Width, Height, SwpNoActivate | SwpShowWindow);
            if (!GetWindowRect(Handle, out placed))
            {
                return;
            }

            width = placed.Right - placed.Left;
            height = placed.Bottom - placed.Top;
        }

        var x = game.Right - width - 16;
        x = Math.Max(game.Left + 8, x);
        x = Math.Max(screen.Left + 8, x);
        x = Math.Min(x, game.Right - width - 8);
        x = Math.Min(x, screen.Right - width - 8);

        y = Math.Max(game.Top + 8, screen.Top + 8);
        y = Math.Min(y, screen.Bottom - height - 8);

        SetWindowPos(Handle, HwndTopmost, x, y, 0, 0, SwpNoSize | SwpNoActivate | SwpShowWindow);
        Visible = true;
    }

    public void HideOverlay()
    {
        if (!IsHandleCreated)
        {
            Visible = false;
            return;
        }

        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SwpHideWindow | SwpNoMove | SwpNoSize | SwpNoActivate);
        Visible = false;
    }

    private void FitTo(int maxPhysicalWidth)
    {
        var size = TextRenderer.MeasureText(LineText, Font);
        var warn = HasWarning ? TextRenderer.MeasureText(_warning, Font) : Size.Empty;
        var width = Math.Max(size.Width, warn.Width) + 32;
        ClientSize = new Size(Math.Clamp(width, 140, maxPhysicalWidth), HasWarning ? 46 : 26);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var dotColor = HasWarning
            ? Color.FromArgb(255, 168, 56)
            : _held ? Color.FromArgb(232, 72, 72) : Color.FromArgb(72, 201, 116);
        using var dot = new SolidBrush(dotColor);
        g.FillEllipse(dot, 8, 8, 10, 10);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        var textColor = Color.FromArgb(232, 236, 240);
        if (!HasWarning)
        {
            TextRenderer.DrawText(g, LineText, Font, new Rectangle(22, 0, Width - 28, Height), textColor, flags);
            return;
        }

        TextRenderer.DrawText(
            g,
            LineText,
            Font,
            new Rectangle(22, 0, Width - 28, Height / 2 + 2),
            textColor,
            flags);
        TextRenderer.DrawText(
            g,
            _warning,
            Font,
            new Rectangle(22, Height / 2 - 2, Width - 28, Height / 2),
            Color.FromArgb(255, 210, 140),
            flags);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);
}
