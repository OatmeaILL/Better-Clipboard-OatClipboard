using System.Runtime.InteropServices;
using System.Text;
using OatClipboard.Core;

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

    private const int VkShift = 0x10;
    private const int VkMenu = 0x12;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private static bool AnyModifierHeld() =>
        IsKeyDown(VkShift) || IsKeyDown(VkControl) || IsKeyDown(VkMenu) ||
        IsKeyDown(VkLWin) || IsKeyDown(VkRWin);

    private static bool IsKeyDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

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

    /// <summary>
    /// 把目标窗口激活到前台，必要时从最小化恢复。
    /// Windows 有前台锁定：后台线程直接 SetForegroundWindow 经常被拒，
    /// 所以先把输入队列挂到当前前台线程上，成功后再摘掉。
    /// </summary>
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

        if (GetForegroundWindow() == hwnd)
        {
            return true;
        }

        var currentThread = GetCurrentThreadId();
        var foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var targetThread = GetWindowThreadProcessId(hwnd, out _);

        var attachedForeground = false;
        var attachedTarget = false;

        try
        {
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attachedForeground = AttachThreadInput(currentThread, foregroundThread, true);
            }

            if (targetThread != 0 && targetThread != currentThread)
            {
                attachedTarget = AttachThreadInput(currentThread, targetThread, true);
            }

            SetForegroundWindow(hwnd);
            return GetForegroundWindow() == hwnd;
        }
        finally
        {
            if (attachedTarget)
            {
                AttachThreadInput(currentThread, targetThread, false);
            }

            if (attachedForeground)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    public static bool IsForeground(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

    /// <summary>窗口是否属于当前进程（主面板或本程序打开的子窗口）。</summary>
    public static bool IsOwnProcessWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out var processId);
        return processId == Environment.ProcessId;
    }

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

    /// <summary>
    /// 激活目标窗口并粘贴一次。焦点切换有延迟，轮询等待而不是盲等。
    /// 主面板和展开文件窗共用这一套，避免两处逻辑各写一份。
    /// </summary>
    public static bool PasteInto(IntPtr target, string logTag)
    {
        try
        {
            if (!Activate(target))
            {
                Log.Warn($"自动粘贴跳过，无法激活目标窗口：{logTag}");
                return false;
            }

            var deadline = Environment.TickCount64 + 500;
            while (Environment.TickCount64 < deadline)
            {
                if (IsForeground(target))
                {
                    // 物理修饰键还按着时不要发送 Ctrl+V：会被组合成 Ctrl+Alt+V / Ctrl+Shift+V 等。
                    while (Environment.TickCount64 < deadline && AnyModifierHeld())
                    {
                        Thread.Sleep(15);
                    }

                    if (AnyModifierHeld())
                    {
                        Log.Warn($"自动粘贴跳过，修饰键仍处于按下状态：{logTag}");
                        return false;
                    }

                    Thread.Sleep(20);
                    if (SendPaste())
                    {
                        Log.Info($"已自动粘贴：{logTag}");
                        return true;
                    }

                    Log.Warn($"自动粘贴失败，按键未发送：{logTag}");
                    return false;
                }

                Thread.Sleep(15);
            }

            Log.Warn($"自动粘贴跳过，目标窗口未取得焦点：{logTag}");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("自动粘贴异常", ex);
            return false;
        }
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

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
