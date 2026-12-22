using System.Runtime.InteropServices;

namespace OatClipboard.UI;

/// <summary>
/// 面板定位用到的少量 Win32 调用。全部按物理像素计算，
/// 避免 WPF 的 Left/Top 在多显示器不同缩放比例下换算出错。
/// </summary>
internal static class ScreenPlacement
{
    private const int MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;

    /// <summary>HWND_NOTOPMOST：取消置顶，但不改变窗口位置。</summary>
    private static readonly IntPtr HwndNotTopmost = new(-2);

    /// <summary>HWND_TOPMOST：重新置顶。</summary>
    private static readonly IntPtr HwndTopmost = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    public struct PixelRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public PixelRect Monitor;
        public PixelRect Work;
        public uint Flags;
    }

    /// <summary>把窗口移到鼠标处（以鼠标为中心），并保证整个窗口留在该显示器工作区内。</summary>
    public static bool PlaceAtCursor(IntPtr hwnd, int margin)
    {
        if (hwnd == IntPtr.Zero || !GetCursorPos(out var cursor) || !GetWindowRect(hwnd, out var window))
        {
            return false;
        }

        if (!TryGetWorkArea(cursor.X, cursor.Y, out var work))
        {
            return false;
        }

        var x = Clamp(cursor.X - window.Width / 2, work.Left + margin, work.Right - window.Width - margin);
        var y = Clamp(cursor.Y - window.Height / 2, work.Top + margin, work.Bottom - window.Height - margin);

        return SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>退场方向。None 表示面板不贴边，采用"下移+淡出"的轻量退场。</summary>
    public enum ExitEdge
    {
        None,
        Top,
        Bottom,
        Left,
        Right
    }

    /// <summary>
    /// 判断面板是否贴着显示器工作区某条边。
    /// 贴边时返回该边和滑出屏幕所需的距离（DIP），否则返回 None。
    /// </summary>
    public static ExitEdge TryGetExitEdge(
        IntPtr hwnd,
        double dpiScale,
        double thresholdDip,
        double gapDip,
        out double distanceDip)
    {
        distanceDip = 0;

        if (hwnd == IntPtr.Zero || dpiScale <= 0 || !GetWindowRect(hwnd, out var window))
        {
            return ExitEdge.None;
        }

        if (!TryGetWorkArea(window.Left, window.Top, out var work))
        {
            return ExitEdge.None;
        }

        var threshold = (int)Math.Round(thresholdDip * dpiScale);
        var gap = (int)Math.Round(gapDip * dpiScale);

        var top = window.Top - work.Top;
        var bottom = work.Bottom - window.Bottom;
        var left = window.Left - work.Left;
        var right = work.Right - window.Right;

        var nearest = Math.Min(Math.Min(top, bottom), Math.Min(left, right));
        if (nearest > threshold)
        {
            return ExitEdge.None;
        }

        if (nearest == top)
        {
            distanceDip = (window.Bottom - work.Top + gap) / dpiScale;
            return ExitEdge.Top;
        }

        if (nearest == bottom)
        {
            distanceDip = (work.Bottom - window.Top + gap) / dpiScale;
            return ExitEdge.Bottom;
        }

        if (nearest == left)
        {
            distanceDip = (window.Right - work.Left + gap) / dpiScale;
            return ExitEdge.Left;
        }

        distanceDip = (work.Right - window.Left + gap) / dpiScale;
        return ExitEdge.Right;
    }

    /// <summary>
    /// 明确取消窗口的置顶状态。子窗口显示前调用一次，
    /// 保证它不会因为任何继承关系被系统放进置顶层。
    /// </summary>
    public static void MakeNonTopmost(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        SetWindowPos(
            hwnd,
            HwndNotTopmost,
            0,
            0,
            0,
            0,
            SwpNoSize | SwpNoMove | SwpNoActivate | SwpNoOwnerZOrder);
    }

    /// <summary>重新置顶。主面板给设置窗让位后用它恢复置顶。</summary>
    public static void MakeTopmost(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        SetWindowPos(
            hwnd,
            HwndTopmost,
            0,
            0,
            0,
            0,
            SwpNoSize | SwpNoMove | SwpNoActivate | SwpNoOwnerZOrder);
    }

    /// <summary>把窗口摆到参考窗口右侧，并保证不超出显示器工作区。</summary>
    public static void PlaceRightOf(IntPtr hwnd, IntPtr reference, int gap)
    {
        if (hwnd == IntPtr.Zero || reference == IntPtr.Zero ||
            !GetWindowRect(reference, out var referenceRect) ||
            !GetWindowRect(hwnd, out var self))
        {
            return;
        }

        var x = referenceRect.Right + gap;
        var y = referenceRect.Top;

        if (TryGetWorkArea(referenceRect.Left, referenceRect.Top, out var work))
        {
            // 右侧放不下时优先摆到参考窗口左侧，而不是直接压回参考窗口上面。
            if (x + self.Width > work.Right)
            {
                var left = referenceRect.Left - gap - self.Width;
                x = left >= work.Left ? left : Clamp(x, work.Left, work.Right - self.Width);
            }

            y = Clamp(y, work.Top, work.Bottom - self.Height);
        }

        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>
    /// 光标所在显示器工作区的高度（DIP）。多屏高度 / DPI 可能不同，
    /// 面板高度必须按光标所在屏换算，不能用主屏的 WorkArea。
    /// </summary>
    public static double GetCursorWorkAreaHeightDip()
    {
        if (!GetCursorPos(out var cursor) || !TryGetWorkArea(cursor.X, cursor.Y, out var work))
        {
            return 0;
        }

        var dpiY = 96u;
        try
        {
            var monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero &&
                GetDpiForMonitor(monitor, 0, out _, out var y) == 0 &&
                y > 0)
            {
                dpiY = y;
            }
        }
        catch
        {
            // 老系统没有 shcore 的 GetDpiForMonitor，按 96 DPI 处理。
        }

        return work.Height * 96.0 / dpiY;
    }

    private static bool TryGetWorkArea(int x, int y, out PixelRect work)
    {
        work = default;

        var monitor = MonitorFromPoint(new PixelPoint { X = x, Y = y }, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        work = info.Work;
        return true;
    }

    private static int Clamp(int value, int min, int max) => max < min ? min : Math.Clamp(value, min, max);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PixelPoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(PixelPoint point, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out PixelRect rect);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr hwnd,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);
}
