using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ShotBox.Services;

public static class WindowCorners
{
    const int CornerPreference = 33;
    const int DoNotRound = 1;

    public static void Square(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            var value = DoNotRound;
            DwmSetWindowAttribute(handle, CornerPreference, ref value, sizeof(int));
        };
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
