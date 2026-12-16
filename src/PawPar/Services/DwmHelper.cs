using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PawPar.Services;

/// <summary>Applies Windows 11 DWM attributes (dark title bar, rounded corners, Mica backdrop).</summary>
public static class DwmHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;
    private const uint SpiGetWorkArea = 0x0030;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, out Rect32 rect, uint winIni);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>
    /// Returns the primary monitor work area (excluding taskbar) in WPF device-independent units.
    /// Avoids relying on SystemParameters.WorkArea, which can be virtualized on high-DPI displays.
    /// </summary>
    public static Rect GetWorkAreaInDips(IntPtr hwnd)
    {
        try
        {
            if (SystemParametersInfo(SpiGetWorkArea, 0, out var rect, 0))
            {
                var dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : 96;
                var scale = dpi > 0 ? dpi / 96.0 : 1.0;
                return new Rect(
                    rect.Left / scale,
                    rect.Top / scale,
                    Math.Max(0, rect.Right - rect.Left) / scale,
                    Math.Max(0, rect.Bottom - rect.Top) / scale);
            }
        }
        catch
        {
            // Fall back to the WPF value.
        }

        return SystemParameters.WorkArea;
    }

    public static void ApplyTheme(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var darkMode = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

            // DWMWCP_ROUND
            var corner = 2;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

            // DWMSBT_MAINWINDOW (Mica), silently ignored on Windows 10
            var backdrop = 2;
            DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
        }
        catch
        {
            // DWM attributes are cosmetic; ignore any failures.
        }
    }
}