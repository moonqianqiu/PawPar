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

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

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