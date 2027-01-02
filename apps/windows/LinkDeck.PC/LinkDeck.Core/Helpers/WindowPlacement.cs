using System.Runtime.InteropServices;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Helpers;

internal static class WindowPlacement
{
    private const int Restore = 9;
    private const uint KeepZOrder = 0x0004;
    private const uint KeepFocus = 0x0010;
    private const uint AsyncPosition = 0x4000;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    public static void Place(string? side)
    {
        if (side is not ("left" or "right")) return;
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero || window == GetDesktopWindow() || window == GetShellWindow()) return;
        var work = Screen.FromHandle(window).WorkingArea;
        int split = work.Left + work.Width / 2;
        int left = side == "left" ? work.Left : split;
        int right = side == "left" ? split : work.Right;
        if (IsZoomed(window) && !ShowWindowAsync(window, Restore)) return;
        if (!SetWindowPos(window, IntPtr.Zero, left, work.Top, right - left, work.Height,
            KeepZOrder | KeepFocus | AsyncPosition))
            FileLogger.Warning("Input", $"Window placement failed ({Marshal.GetLastWin32Error()})");
    }
}
