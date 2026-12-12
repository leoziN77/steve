using System.Runtime.InteropServices;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using Window = System.Windows.Window;

namespace Steve;

internal sealed record Display(Forms.Screen Screen, int Number)
{
    public override string ToString() => $"Monitor {Number}{(Screen.Primary ? " · Principal" : "")}   |   {Screen.Bounds.Width} × {Screen.Bounds.Height}";
}

internal static class Monitors
{
    public static Display[] All() => Forms.Screen.AllScreens.Select((screen, index) =>
    {
        var name = screen.DeviceName;
        var marker = name.LastIndexOf("DISPLAY", StringComparison.Ordinal);
        return new Display(screen, marker >= 0 && int.TryParse(name[(marker + 7)..], out var number) ? number : index + 1);
    }).OrderBy(display => display.Number).ToArray();

    public static Forms.Screen Selected(string? name) =>
        (name is null ? All().FirstOrDefault(display => !display.Screen.Primary)?.Screen
            : Forms.Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == name)) ?? Forms.Screen.PrimaryScreen!;

    public static System.Windows.Size WorkAreaInDips(Forms.Screen screen)
    {
        var area = screen.WorkingArea;
        var scale = Scale(screen);
        return new System.Windows.Size(area.Width / scale, area.Height / scale);
    }

    public static void Place(Window window, Forms.Screen screen, double offset, bool center)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        var area = screen.WorkingArea;
        var scale = Scale(screen);
        var width = center && window.ActualWidth == 0 ? window.Width : window.ActualWidth;
        var height = center && window.ActualHeight == 0 ? window.Height : window.ActualHeight;
        var left = area.Left + (area.Width - width * scale) / 2;
        var top = area.Top + (center ? Math.Max(0, (area.Height - height * scale) / 2) : offset * scale);
        SetWindowPos(handle, IntPtr.Zero, (int)Math.Round(left), (int)Math.Round(top), 0, 0, 0x0015);
    }

    private static double Scale(Forms.Screen screen)
    {
        var area = screen.WorkingArea;
        var monitor = MonitorFromPoint(new Point(area.Left + area.Width / 2, area.Top + area.Height / 2), 2);
        return GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Point(int X, int Y);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
