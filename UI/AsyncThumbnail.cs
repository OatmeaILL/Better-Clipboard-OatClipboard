using System.Windows;
using System.Windows.Controls;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 异步缩略图。绑定路径后先查缓存，未命中就后台解码，完成后回 UI 线程赋值。
/// 若在 IValueConverter 里同步解码，滚动到图片区时每张图会阻塞界面线程 10–30ms。
/// </summary>
public sealed class AsyncThumbnail : Image
{
    public static readonly DependencyProperty SourcePathProperty = DependencyProperty.Register(
        nameof(SourcePath), typeof(string), typeof(AsyncThumbnail),
        new PropertyMetadata(null, OnSourcePathChanged));

    private CancellationTokenSource? _load;

    public string? SourcePath
    {
        get => (string?)GetValue(SourcePathProperty);
        set => SetValue(SourcePathProperty, value);
    }

    private static void OnSourcePathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((AsyncThumbnail)d).Reload();

    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);

        // 离开视觉树（容器回收）时没必要再解码，取消挂起的加载，避免滚出屏幕的卡片继续占线程池。
        if (VisualParent is null)
        {
            _load?.Cancel();
            _load = null;
            return;
        }

        // 虚拟化容器回收后控件可能被复用到别的条目上：路径没变也要重新确认一次缓存。
        Reload();
    }

    private void Reload()
    {
        // 依赖属性回调理论上都在 UI 线程，但绑定引擎在极少数路径下会从别的线程推值，
        // 统一切回 Dispatcher，避免后面碰 ImageSource 时抛跨线程异常。
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(Reload));
            return;
        }

        _ = ReloadCore();
    }

    private async Task ReloadCore()
    {
        // async 方法漏出的异常要兜住：缩略图失败只影响这一张图，不能终止进程。
        try
        {
            _load?.Cancel();
            _load = null;

            var path = SourcePath;
            if (string.IsNullOrEmpty(path))
            {
                Source = null;
                return;
            }

            if (ThumbnailConverter.TryGet(path, out var cached))
            {
                Source = cached;
                return;
            }

            // 先清空，避免闪现上一条记录（容器回收时 Source 还留着旧图）。
            Source = null;

            var cts = new CancellationTokenSource();
            _load = cts;
            try
            {
                // 低性能模式：滚动期间先不解码，等停下来再补。
                // 快速拖动时新露出的卡片会一个接一个触发解码，这是拖动时 CPU 和磁盘的主要来源。
                if (PerformanceMode.Enabled)
                {
                    await ScrollActivity.WaitForIdleAsync(
                        TimeSpan.FromMilliseconds(220), TimeSpan.FromSeconds(2), cts.Token);
                }

                // 后台解码。await 之后不保证回到 UI 线程，所以结果统一用 Dispatcher 送回去。
                var image = await ThumbnailConverter.LoadAsync(path);

                await Dispatcher.InvokeAsync(() =>
                {
                    // 等待期间控件可能被回收、路径换成别的条目，旧结果必须丢弃。
                    if (!cts.IsCancellationRequested)
                    {
                        Source = image;
                    }
                });
            }
            finally
            {
                if (ReferenceEquals(_load, cts))
                {
                    _load = null;
                }

                // 取消路径（例如在等滚动空闲时被换掉）也要释放 CTS。
                cts.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            // 控件被回收或路径换了：正常取消，不记日志。
        }
        catch (Exception ex)
        {
            // 这里不能读 SourcePath：异常可能就是因为非 UI 线程访问依赖属性。
            Log.Warn("缩略图赋值失败：" + ex);
        }
    }
}
