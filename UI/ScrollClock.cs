using System.Runtime.InteropServices;
using System.Windows.Threading;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 滚动节拍器：后台线程用高精度等待定时器按显示器刷新率唤醒，把一次更新投递到 UI 线程。
///
/// 不用 DispatcherTimer：它走 WM_TIMER，被系统定时器分辨率锁在 15.6ms（约 64fps），
/// 5ms 间隔和 timeBeginPeriod(1) 都压不下去。也不用 CompositionTarget.Rendering：
/// 在渲染回调里改滚动位置会同步触发下一轮渲染，形成重入风暴，把一次滚动放大成上千次布局。
/// </summary>
internal sealed class ScrollClock : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x001F0003;
    private const int VRefresh = 116;

    private readonly Dispatcher _dispatcher;
    private readonly Func<IntPtr> _handle;
    private readonly Action _tick;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly ManualResetEventSlim _idle = new(true);

    private volatile bool _running;
    private volatile bool _disposed;
    private bool _fallbackLogged;
    private int _intervalMs = 8;

    public ScrollClock(Dispatcher dispatcher, Func<IntPtr> handle, Action tick)
    {
        _dispatcher = dispatcher;
        _handle = handle;
        _tick = tick;
        _thread = new Thread(Loop) { IsBackground = true, Name = "OatClipboard.ScrollClock" };
        _thread.Start();
    }

    public bool IsRunning => _running;

    public void Start()
    {
        _intervalMs = ComputeIntervalMs();
        _running = true;
        _wake.Set();
    }

    public void Stop() => _running = false;

    /// <summary>窗口关闭时调用，让后台线程退出。之后的 Start 不再生效。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _running = false;
        _wake.Set();
        _idle.Set();
    }

    /// <summary>按窗口所在显示器的刷新率定节拍。60Hz 就走 60，高刷最多压到 8ms（约 125fps）。</summary>
    private int ComputeIntervalMs()
    {
        // 低性能模式：滚动节拍也锁到 60 帧，避免高刷屏上每 8ms 就改一次偏移量。
        if (PerformanceMode.Enabled)
        {
            return 16;
        }

        var hz = 60;
        try
        {
            var hwnd = _handle();
            var dc = GetDC(hwnd);
            if (dc != IntPtr.Zero)
            {
                var value = GetDeviceCaps(dc, VRefresh);
                ReleaseDC(hwnd, dc);
                if (value >= 30)
                {
                    hz = value;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"读取刷新率失败，按 60Hz 处理：{ex.Message}");
        }

        return (int)Math.Round(Math.Clamp(1000.0 / hz, 8.0, 16.7));
    }

    private void Loop()
    {
        while (!_disposed)
        {
            _wake.Wait();
            _wake.Reset();

            if (!_running)
            {
                continue;
            }

            var timer = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess);
            if (timer == IntPtr.Zero)
            {
                if (!_fallbackLogged)
                {
                    _fallbackLogged = true;
                    Log.Warn($"高精度定时器创建失败，滚动退回系统定时器：{Marshal.GetLastWin32Error()}");
                }

                FallbackLoop();
                continue;
            }

            var due = -10000L * _intervalMs;
            if (!SetWaitableTimer(timer, ref due, _intervalMs, IntPtr.Zero, IntPtr.Zero, false))
            {
                Log.Warn($"等待定时器设置失败，滚动退回系统定时器：{Marshal.GetLastWin32Error()}");
                CloseHandle(timer);
                FallbackLoop();
                continue;
            }

            while (_running && !_disposed)
            {
                // 50ms 超时只是为了能及时响应 Stop，正常情况由定时器按周期唤醒。
                var wait = WaitForSingleObject(timer, 50);
                if (wait == 0xFFFFFFFF)
                {
                    // 句柄失效时不能让循环空转：停表，下一次滚轮会重新创建。
                    Log.Error("等待定时器失败，滚动动画提前结束", new InvalidOperationException($"WaitForSingleObject={wait}"));
                    _running = false;
                    break;
                }

                PostTick();
            }

            CloseHandle(timer);
            _idle.Set();
        }
    }

    /// <summary>高精度定时器不可用时的兜底：仍然投递，只是节拍可能被系统拉到 15.6ms。</summary>
    private void FallbackLoop()
    {
        while (_running && !_disposed)
        {
            Thread.Sleep(_intervalMs);
            PostTick();
        }
    }

    /// <summary>把一次推进投递到 UI 线程；上一拍还没消化完就跳过，宁可少画几帧也不把队列堆起来。</summary>
    private void PostTick()
    {
        if (!_running || _disposed)
        {
            return;
        }

        if (!_idle.Wait(100))
        {
            return;
        }

        _idle.Reset();
        _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            try
            {
                if (_running && !_disposed)
                {
                    _tick();
                }
            }
            catch (Exception ex)
            {
                // 单帧推进失败不能让整个进程崩掉；停表，下一次滚轮会重新起步。
                Log.Error("滚动动画帧执行失败", ex);
                _running = false;
            }
            finally
            {
                _idle.Set();
            }
        }));
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(
        IntPtr handle, ref long dueTime, int period, IntPtr routine, IntPtr argument, bool resume);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr dc, int index);
}
