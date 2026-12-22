using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace OatClipboard.Core;

/// <summary>
/// 消息专用窗口：负责监听剪切板变化和接收全局快捷键。
/// 独立于界面面板，面板未创建时也能持续工作。
/// </summary>
internal sealed class MessageWindow : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int WM_HOTKEY = 0x0312;
    private const int HotkeyId = 1;
    private const int WinVHotkeyId = 2;
    private const uint ModWin = 0x0008;
    private const uint KeyV = 0x56;
    private static readonly IntPtr MessageOnlyParent = new(-3);

    private readonly HwndSource _source;
    private bool _hotkeyRegistered;
    private bool _winVRegistered;

    public MessageWindow()
    {
        var parameters = new HwndSourceParameters("OatClipboard.MessageWindow")
        {
            ParentWindow = MessageOnlyParent
        };

        _source = new HwndSource(parameters);
        _source.AddHook(Hook);

        if (!AddClipboardFormatListener(_source.Handle))
        {
            Log.Error("注册剪切板监听失败");
        }
    }

    public event Action? ClipboardUpdated;

    public event Action? HotkeyPressed;

    public event Action? WinVPressed;

    /// <summary>当前会话是否真的注册上了 Win+V（注册表里设置过不代表本次已生效）。</summary>
    public bool WinVRegistered => _winVRegistered;

    public bool RegisterHotkey(HotkeyPreset preset)
    {
        UnregisterHotkey();

        var (modifiers, key) = preset.ToWin32();
        if (!RegisterHotKey(_source.Handle, HotkeyId, modifiers, key))
        {
            Log.Warn($"注册全局快捷键失败（可能已被占用）：{preset.ToDisplay()}");
            return false;
        }

        _hotkeyRegistered = true;
        Log.Info($"全局快捷键已注册：{preset.ToDisplay()}");
        return true;
    }

    public void UnregisterHotkey()
    {
        if (_hotkeyRegistered)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _hotkeyRegistered = false;
        }
    }

    /// <summary>
    /// 用系统热键注册接管 Win+V。
    /// 成功说明这个组合没有被系统外壳占用，能干净地拦下来，没有任何输入副作用；
    /// 失败（通常是系统剪贴板已经占着）就如实返回 false，不做其它激进手段。
    /// </summary>
    public bool RegisterWinV()
    {
        UnregisterWinV();

        if (!RegisterHotKey(_source.Handle, WinVHotkeyId, ModWin, KeyV))
        {
            Log.Warn($"注册 Win+V 失败（系统已占用），错误码 {Marshal.GetLastWin32Error()}");
            return false;
        }

        _winVRegistered = true;
        Log.Info("已接管 Win+V（系统剪贴板快捷键）");
        return true;
    }

    public void UnregisterWinV()
    {
        if (_winVRegistered)
        {
            UnregisterHotKey(_source.Handle, WinVHotkeyId);
            _winVRegistered = false;
        }
    }

    public void Dispose()
    {
        RemoveClipboardFormatListener(_source.Handle);
        UnregisterHotkey();
        UnregisterWinV();
        _source.RemoveHook(Hook);
        _source.Dispose();
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            handled = true;

            // 本程序自己写回剪切板产生的事件直接忽略，避免自己捕获自己。
            if (IsOwnedByThisProcess())
            {
                return IntPtr.Zero;
            }

            ClipboardUpdated?.Invoke();
        }
        else if (msg == WM_HOTKEY)
        {
            handled = true;

            if (wParam.ToInt32() == WinVHotkeyId)
            {
                WinVPressed?.Invoke();
            }
            else
            {
                HotkeyPressed?.Invoke();
            }
        }

        return IntPtr.Zero;
    }

    private static bool IsOwnedByThisProcess()
    {
        var owner = GetClipboardOwner();
        if (owner == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(owner, out var processId);
        return processId == Environment.ProcessId;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
