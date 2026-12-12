using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Threading;

namespace Steve;

public enum DictationKey { LeftCtrl, RightCtrl, LeftAlt, RightAlt }

internal sealed class DictationShortcut : IDisposable
{
    private readonly Dispatcher dispatcher;
    private readonly Action start;
    private readonly Action finish;
    private readonly Action<bool> cancel;
    private readonly HookProcedure callback;
    private IntPtr handle;
    private uint key;
    private bool armed;
    private bool pressed;
    private bool escaping;
    private bool altGrControl;
    public bool Active { get; set; }
    public bool IsHeld => pressed && armed;

    public DictationShortcut(Dispatcher dispatcher, Action start, Action finish, Action<bool> cancel)
    {
        this.dispatcher = dispatcher;
        this.start = start;
        this.finish = finish;
        this.cancel = cancel;
        callback = Filter;
    }

    public void Set(bool enabled, DictationKey shortcut)
    {
        key = shortcut switch { DictationKey.RightCtrl => 0xA3, DictationKey.LeftAlt => 0xA4, DictationKey.RightAlt => 0xA5, _ => 0xA2 };
        armed = pressed = altGrControl = false;
        if (!enabled)
        {
            Dispose();
            return;
        }
        if (handle == IntPtr.Zero)
        {
            handle = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
            if (handle == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private IntPtr Filter(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            var input = Marshal.PtrToStructure<KeyboardEvent>(data);
            var msg = message.ToInt32();
            var down = msg is 0x100 or 0x104;
            var up = msg is 0x101 or 0x105;
            if (input.Key == 0xA2 && input.ScanCode == 0x21D)
            {
                // Windows reports a synthesized left Ctrl as part of a physical AltGr press.
                altGrControl = down;
                return CallNextHookEx(handle, code, message, data);
            }
            if ((input.Flags & 0x10) == 0)
            {
                var virtualKey = NormalizeModifier(input.Key, input.ScanCode, input.Flags);
                if (virtualKey == 0x1B && (((Active || armed) && down) || escaping))
                {
                    if (!escaping && down)
                    {
                        armed = false;
                        dispatcher.BeginInvoke(() => cancel(true), DispatcherPriority.Input);
                    }
                    escaping = !up;
                    return new IntPtr(1);
                }

                if (virtualKey == key)
                {
                    if (down && !pressed)
                    {
                        pressed = true;
                        armed = !OtherModifierHeld();
                        if (armed)
                        {
                            if (key is 0xA4 or 0xA5)
                                dispatcher.BeginInvoke(PreserveAltFocus, DispatcherPriority.Input);
                            dispatcher.BeginInvoke(start, DispatcherPriority.Input);
                        }
                    }
                    else if (up)
                    {
                        if (armed)
                            dispatcher.BeginInvoke(finish, DispatcherPriority.Input);
                        pressed = armed = false;
                    }
                }
                else if (down && armed)
                {
                    armed = false;
                    dispatcher.BeginInvoke(() => cancel(false), DispatcherPriority.Input);
                }
            }
        }
        return CallNextHookEx(handle, code, message, data);
    }

    internal static uint NormalizeModifier(uint virtualKey, uint scanCode, uint flags) => virtualKey switch
    {
        0x11 when (scanCode & 0xFF) == 0x1D => (flags & 1) != 0 ? 0xA3u : 0xA2u,
        0x12 when (scanCode & 0xFF) == 0x38 => (flags & 1) != 0 ? 0xA5u : 0xA4u,
        _ => virtualKey
    };

    private void PreserveAltFocus()
    {
        if (armed && pressed && IsDown((int)key))
            DictationTarget.MaskAltMenu();
    }

    private bool OtherModifierHeld() =>
        (key != 0xA2 && !(key == 0xA5 && altGrControl) && IsDown(0xA2)) || (key != 0xA3 && IsDown(0xA3)) ||
        (key != 0xA4 && IsDown(0xA4)) || (key != 0xA5 && IsDown(0xA5)) ||
        IsDown(0x10) || IsDown(0x5B) || IsDown(0x5C);

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    public void Dispose()
    {
        if (handle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(handle);
            handle = IntPtr.Zero;
        }
        Active = armed = pressed = escaping = altGrControl = false;
    }

    private delegate IntPtr HookProcedure(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardEvent
    {
        public uint Key, ScanCode, Flags, Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int hook, HookProcedure callback, IntPtr module, uint thread);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}

internal sealed record DictationTarget(IntPtr Window, int[] RuntimeId)
{
    public bool IsForeground => Window == GetForegroundWindow();
    public static IntPtr ForegroundWindow => GetForegroundWindow();

    public static DictationTarget? Capture()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero)
            return null;
        try
        {
            var focused = AutomationElement.FocusedElement;
            var id = EditableId(focused, window, out var blocked);
            if (id is null && !blocked)
            {
                var root = AutomationElement.FromHandle(window);
                foreach (AutomationElement candidate in root.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true)))
                {
                    id = EditableId(candidate, window, out blocked);
                    if (id is not null || blocked)
                        break;
                }
            }
            return !blocked && id is { Length: > 0 } && window == GetForegroundWindow() ? new(window, id) : null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException) { return null; }
    }

    private static int[]? EditableId(AutomationElement? focused, IntPtr window, out bool blocked)
    {
        blocked = false;
        if (focused is null || !focused.Current.IsEnabled)
            return null;

        // A provider can focus a read-only document peer inside the editable control.
        int[]? id = null;
        var password = false;
        var inWindow = false;
        var field = focused;
        for (var depth = 0; field is not null && depth < 32; depth++, field = TreeWalker.RawViewWalker.GetParent(field))
        {
            var current = field.Current;
            password |= current.IsPassword;
            if (!password && id is null && current.IsEnabled && IsEditable(field))
                id = field.GetRuntimeId();
            var handle = (IntPtr)current.NativeWindowHandle;
            if (handle == window)
                return MarkEditable(id, password, out blocked);
            if (handle != IntPtr.Zero && GetAncestor(handle, 2) == window)
                inWindow = true;
        }
        return inWindow ? MarkEditable(id, password, out blocked) : null;
    }

    private static int[]? MarkEditable(int[]? id, bool password, out bool blocked)
    {
        blocked = password;
        return password ? null : id;
    }

    private static bool IsEditable(AutomationElement field)
    {
        var kind = field.Current.ControlType;
        if (kind != ControlType.Document && kind != ControlType.Edit && kind != ControlType.Group && kind != ControlType.Custom)
            return false;
        var hasValue = field.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && pattern is ValuePattern;
        if (pattern is ValuePattern value && !value.Current.IsReadOnly)
            return true;
        if (field.TryGetCurrentPattern(TextPattern.Pattern, out pattern) && pattern is TextPattern text &&
            text.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is bool readOnly)
            return !readOnly;
        return !hasValue && kind == ControlType.Edit;
    }

    internal static void MaskAltMenu()
    {
        // An unassigned virtual key keeps a bare Alt tap from activating the window menu.
        Input[] mask =
        [
            new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { VirtualKey = 0xE8 } } },
            new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { VirtualKey = 0xE8, Flags = 2 } } }
        ];
        SendInput((uint)mask.Length, mask, Marshal.SizeOf<Input>());
    }

    public bool TryWrite(string text, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Capture() is not { } current || Window != current.Window || !RuntimeId.SequenceEqual(current.RuntimeId))
            return false;

        var inputs = new Input[text.Length * 2];
        for (var index = 0; index < text.Length; index++)
        {
            inputs[index * 2] = new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { ScanCode = text[index], Flags = 4 } } };
            inputs[index * 2 + 1] = new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { ScanCode = text[index], Flags = 6 } } };
        }
        cancellation.ThrowIfCancellationRequested();
        return IsForeground && SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] private MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort VirtualKey, ScanCode; public uint Flags, Time; public UIntPtr Info; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Info; }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int elementSize);
}
