using System.Runtime.InteropServices;
using System.Text;

namespace OatClipboard.UI;

/// <summary>
/// 负责把焦点交还打开面板前的窗口，并发送一次 Ctrl+V。
/// 安全约定：只有确认前台窗口确实就是目标窗口时才发送按键，
/// 否则宁愿只把内容放进剪切板，也不把粘贴发到别的程序里。
/// </summary>
internal static class InputSender
{
    private const uint InputKeyboard = 1;
    private const uint KeyeventfKeyup = 0x0002;
    private const int SwRestore = 9;
    private const ushort VkControl = 0x11;
    private const ushort VkV = 0x56;

    public static IntPtr GetForeground()
    {
        try
        {
            return GetForegroundWindow();
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    /// <summary>是否是一个可粘贴的窗口：存在、可见、且不属于本程序。</summary>
    public static bool IsUsableTarget(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd))
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out var processId);
        return processId != Environment.ProcessId;
    }

    /// <summary>任务栏、桌面这类窗口没有可粘贴的内容，遇到时沿用上一次记住的目标。</summary>
    public static bool IsShellSurface(IntPtr hwnd)
    {
        var builder = new StringBuilder(64);
        if (GetClassName(hwnd, builder, builder.Capacity) == 0)
        {
            return false;
        }

        return builder.ToString() is
            "Shell_TrayWnd" or
            "Shell_SecondaryTrayWnd" or
            "NotifyIconOverflowWindow" or
            "Progman" or
            "WorkerW";
    }

    /// <summary>把目标窗口激活到前台，必要时从最小化恢复。</summary>
    public static bool Activate(IntPtr hwnd)
    {
        if (!IsUsableTarget(hwnd))
        {
            return false;
        }

        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }

        return GetForegroundWindow() == hwnd || SetForegroundWindow(hwnd);
    }

    public static bool IsForeground(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

    /// <summary>发送 Ctrl+V。调用方必须先确认前台窗口正确。</summary>
    public static bool SendPaste()
    {
        var inputs = new[]
        {
            CreateKey(VkControl, false),
            CreateKey(VkV, false),
            CreateKey(VkV, true),
            CreateKey(VkControl, true)
        };

        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    private static Input CreateKey(ushort key, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Union = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                VirtualKey = key,
                Flags = keyUp ? KeyeventfKeyup : 0
            }
        }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    // union 的尺寸取三个成员里最大的那个，保证结构体大小与 Win32 一致。
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Message;
        public ushort ParameterLow;
        public ushort ParameterHigh;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
}
