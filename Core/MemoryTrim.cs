using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace OatClipboard.Core;

/// <summary>
/// 闲置内存回收：把本进程的物理页交还系统，降低任务管理器里的占用数字。
/// 只影响内存，不丢任何数据；下次需要时会由系统按需换回。
/// 复制大图会瞬时占用几十 MB（位图 + 独立副本 + 编码缓冲），
/// 这些页在复制完成后往往还挂在工作集里，看起来就像"内存一直很高"。
/// </summary>
internal static class MemoryTrim
{
    /// <summary>延迟回收的时间：期间又有新复制或面板被唤出，就重新计时。</summary>
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(60);

    private static DispatcherTimer? _timer;
    private static Func<bool>? _canTrim;

    /// <summary>
    /// 安排一次延迟回收。真正执行前会再问一次 canTrim，
    /// 避免这 60 秒内面板又被打开、回收反而造成换页卡顿。
    /// 可以从任意线程调用。
    /// </summary>
    public static void ScheduleLater(Func<bool> canTrim) => OnUiThread(() =>
    {
        var timer = EnsureTimer();
        _canTrim = canTrim;
        timer.Stop();
        timer.Start();
    });

    /// <summary>取消尚未执行的回收（例如面板即将唤出）。可以从任意线程调用。</summary>
    public static void Cancel() => OnUiThread(() => _timer?.Stop());

    public static void TrimNow() => OnUiThread(TrimCore);

    private static DispatcherTimer EnsureTimer()
    {
        if (_timer is not null)
        {
            return _timer;
        }

        _timer = new DispatcherTimer { Interval = Delay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            if (_canTrim?.Invoke() == true)
            {
                TrimCore();
            }
        };
        return _timer;
    }

    private static void TrimCore()
    {
        try
        {
            var before = Environment.WorkingSet;
            if (!EmptyWorkingSet(GetCurrentProcess()))
            {
                return;
            }

            // EmptyWorkingSet 之后立刻读工作集经常是 0，只记录回收前的量就够了。
            Log.Info($"空闲回收工作集（回收前 {before / (1024 * 1024)} MB）");
        }
        catch (Exception ex)
        {
            Log.Warn("回收工作集失败：" + ex.Message);
        }
    }

    /// <summary>DispatcherTimer 只能在其所属线程操作；调用方可能来自监听线程。</summary>
    private static void OnUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            try
            {
                dispatcher.BeginInvoke(action);
            }
            catch (Exception ex)
            {
                Log.Warn("切换回界面线程失败：" + ex.Message);
            }
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);
}
