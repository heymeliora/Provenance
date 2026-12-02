using Microsoft.UI.Xaml;

namespace Provenance.WinUI.Win32;

internal static class WindowLayout
{
    private const uint SwpNoMove = 0x0002, SwpNoZOrder = 0x0004;

    internal static void SetSize(Window window, int width, int height)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        TrayApi.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, width, height, SwpNoMove | SwpNoZOrder);
    }
}
