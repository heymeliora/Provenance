using System.Runtime.InteropServices;

namespace Provenance.WinUI.Win32;

internal static class Keyboard
{
    private const int ShiftKey = 0x10;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    internal static bool ShiftDown => (GetAsyncKeyState(ShiftKey) & 0x8000) != 0;
}
