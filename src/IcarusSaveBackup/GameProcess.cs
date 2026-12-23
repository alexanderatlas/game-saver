using System.Diagnostics;
using System.Runtime.InteropServices;

namespace IcarusSaveBackup;

public static class GameProcess
{
    private static readonly string[] ProcessNames =
    [
        "Icarus-Win64-Shipping",
        "Icarus"
    ];

    public static bool IsIcarusRunning()
    {
        foreach (var name in ProcessNames)
        {
            try
            {
                var matches = Process.GetProcessesByName(name);
                foreach (var process in matches) process.Dispose();
                if (matches.Length > 0) return true;
            }
            catch
            {
                // Ignore access errors for individual names.
            }
        }

        return false;
    }

    public static bool TryGetMainWindow(out Rectangle bounds) =>
        TryWindow("Icarus-Win64-Shipping", out bounds) || TryWindow("Icarus", out bounds);

    public static bool TryGetGameWindow(out Rectangle bounds) =>
        TryWindow("Icarus-Win64-Shipping", out bounds, minWidth: 640, minHeight: 360);

    private static bool TryWindow(string name, out Rectangle bounds, int minWidth = 320, int minHeight = 240)
    {
        bounds = Rectangle.Empty;
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(name);
        }
        catch
        {
            return false;
        }

        var found = false;
        foreach (var process in processes)
        {
            try
            {
                if (found || process.HasExited)
                {
                    continue;
                }

                var handle = process.MainWindowHandle;
                if (handle == IntPtr.Zero ||
                    !IsWindow(handle) ||
                    !IsWindowVisible(handle) ||
                    IsIconic(handle) ||
                    !GetWindowRect(handle, out var rect))
                {
                    continue;
                }

                var width = rect.Right - rect.Left;
                var height = rect.Bottom - rect.Top;
                if (width < minWidth || height < minHeight)
                {
                    continue;
                }

                bounds = new Rectangle(rect.Left, rect.Top, width, height);
                found = true;
            }
            catch
            {
                // Process can exit while we inspect it.
            }
            finally
            {
                process.Dispose();
            }
        }

        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);
}
