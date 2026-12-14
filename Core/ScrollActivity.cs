using System.Diagnostics;

namespace OatClipboard.Core;

/// <summary>
/// 记录列表最近一次滚动的时间。低性能模式据此判断"是否正在滚动"，
/// 滚动期间先不解码缩略图，避免快速拖动时把 CPU 和磁盘打满。
/// </summary>
internal static class ScrollActivity
{
    private static long _lastTicks;

    /// <summary>每次滚动或内容高度变化时调用。</summary>
    public static void Note() => Interlocked.Exchange(ref _lastTicks, Stopwatch.GetTimestamp());

    public static bool IsRecentlyScrolling(TimeSpan window)
    {
        var last = Interlocked.Read(ref _lastTicks);
        if (last == 0)
        {
            return false;
        }

        var elapsedMs = (Stopwatch.GetTimestamp() - last) * 1000.0 / Stopwatch.Frequency;
        return elapsedMs < window.TotalMilliseconds;
    }

    /// <summary>
    /// 等到停止滚动一段安静时间再返回。maxWait 是上限，避免用户一直滚导致永远不返回；
    /// 控件被回收时由 token 取消。
    /// </summary>
    public static async Task WaitForIdleAsync(TimeSpan idle, TimeSpan maxWait, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        while (IsRecentlyScrolling(idle))
        {
            token.ThrowIfCancellationRequested();

            var waitedMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            if (waitedMs > maxWait.TotalMilliseconds)
            {
                return;
            }

            await Task.Delay(60, token).ConfigureAwait(false);
        }
    }
}
