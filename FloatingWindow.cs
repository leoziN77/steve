using System.Runtime.InteropServices;
using System.Windows.Interop;
using Window = System.Windows.Window;

namespace Steve;

internal static class FloatingWindow
{
    private const int ExtendedStyle = -20;
    private const int ToolWindow = 0x80;
    private const int AppWindow = 0x40000;
    private const int NoActivate = 0x08000000;
    private const uint NoSizeOrMove = 0x03;
    private const uint NoZOrder = 0x04;
    private const uint KeepFocus = 0x10;
    private const uint RefreshFrame = 0x20;
    private static readonly IntPtr Topmost = new(-1);
    private const int ShowWithoutActivation = 4;

    public static void Configure(Window window, bool passive = false)
    {
        window.SourceInitialized += (_, _) => SetPassive(window, passive);
    }

    public static void SetPassive(Window window, bool passive)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        var style = GetWindowLong(handle, ExtendedStyle);
        var desired = ((style | ToolWindow) & ~(AppWindow | NoActivate)) | (passive ? NoActivate : 0);
        if (desired != style)
        {
            SetWindowLong(handle, ExtendedStyle, desired);
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, NoSizeOrMove | NoZOrder | KeepFocus | RefreshFrame);
        }
    }

    public static void KeepAbove(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;
        if (IsIconic(handle))
            ShowWindow(handle, ShowWithoutActivation);
        SetWindowPos(handle, Topmost, 0, 0, 0, 0, NoSizeOrMove | KeepFocus);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);
}
