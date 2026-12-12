using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Forms = System.Windows.Forms;

namespace Steve;

internal sealed record ProgramUsage(string Name, long Memory, double Cpu);
internal sealed record Usage(double? Cpu, double Memory, long UsedMemory, long TotalMemory, ProgramUsage[] Programs);

internal sealed class DesktopStatus
{
    private (ulong Idle, ulong Total)? lastCpu;
    private Dictionary<int, double> lastPrograms = new();
    private long lastSample;

    public Usage Sample()
    {
        double? cpu = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var total = kernel.Value + user.Value;
            if (lastCpu is { } last && total > last.Total && idle.Value >= last.Idle)
                cpu = Math.Clamp((1 - (double)(idle.Value - last.Idle) / (total - last.Total)) * 100, 0, 100);
            lastCpu = (idle.Value, total);
        }

        var memory = new MemoryInfo { Size = (uint)Marshal.SizeOf<MemoryInfo>() };
        GlobalMemoryStatusEx(ref memory);
        var now = Stopwatch.GetTimestamp();
        var interval = lastSample == 0 ? 0 : Stopwatch.GetElapsedTime(lastSample, now).TotalMilliseconds;
        var programs = new List<ProgramUsage>();
        var sample = new Dictionary<int, double>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var name = process.ProcessName;
                    var used = process.WorkingSet64;
                    if (process.Id == 0 || used <= 0)
                        continue;
                    var usage = 0.0;
                    try
                    {
                        var elapsed = process.TotalProcessorTime.TotalMilliseconds;
                        sample[process.Id] = elapsed;
                        if (interval > 0 && lastPrograms.TryGetValue(process.Id, out var previous))
                            usage = Math.Clamp((elapsed - previous) / (interval * Environment.ProcessorCount) * 100, 0, 100);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    programs.Add(new ProgramUsage(name, used, usage));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        lastPrograms = sample;
        lastSample = now;
        var top = programs.GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ProgramUsage(group.Key, group.Sum(item => item.Memory), group.Sum(item => item.Cpu)))
            .OrderByDescending(item => item.Memory).Take(4).ToArray();
        return new Usage(cpu, memory.Load, (long)(memory.TotalPhysical - memory.AvailablePhysical), (long)memory.TotalPhysical, top);
    }

    public static bool IsFullscreen(Forms.Screen display)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid == Environment.ProcessId
            || !IsWindowVisible(hwnd) || IsIconic(hwnd))
            return false;

        var name = new StringBuilder(128);
        GetClassName(hwnd, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "MultitaskingViewFrame" or "TaskSwitcherWnd" or "XamlExplorerHostIslandWindow")
            return false;

        if (IsZoomed(hwnd) && ((long)GetWindowLongPtr(hwnd, -16) & 0x00C00000) == 0x00C00000)
            return false;

        if (DwmGetWindowAttribute(hwnd, 9, out var bounds, Marshal.SizeOf<NativeRect>()) != 0 && !GetWindowRect(hwnd, out bounds))
            return false;

        var screen = display.Bounds;
        const int tolerance = 3;
        return Math.Abs(bounds.Left - screen.Left) <= tolerance && Math.Abs(bounds.Right - screen.Right) <= tolerance
            && Math.Abs(bounds.Top - screen.Top) <= tolerance && Math.Abs(bounds.Bottom - screen.Bottom) <= tolerance;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low, High;
        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfo
    {
        public uint Size, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryInfo info);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);
    private static IntPtr GetWindowLongPtr(IntPtr window, int index) => IntPtr.Size == 8 ? GetWindowLongPtr64(window, index) : new IntPtr(GetWindowLong(window, index));
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect rect, int size);
}
