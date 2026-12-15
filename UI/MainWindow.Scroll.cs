using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 列表滚动：滚轮平滑滚动、跳转、锚定校正、缩略图预取，
/// 以及缓存 ScrollViewer 失效时的重新定位。
/// </summary>
public partial class MainWindow
{
    /// <summary>滚轮每一格滚动的像素数。</summary>
    private const double WheelStep = 110;

    /// <summary>一次滚动的缓动时长。</summary>
    private const int ScrollDurationMs = 160;

    /// <summary>跳转到某一天时的滚动时长，距离更长，给足时间才看得出是"滑过去"。</summary>
    private const int JumpScrollDurationMs = 300;

    /// <summary>条目卡片行高：72 的卡片 + 6 的下边距。</summary>
    private const double EntryRowHeight = 78;

    /// <summary>日期标题行高：与 DayHeaderItemStyle 的 Height 保持一致。</summary>
    private const double DayHeaderRowHeight = 40;

    /// <summary>
    /// 滚轮平滑滚动：接管默认的整格跳动，用固定间隔的定时器把位置缓动到目标值。
    /// 不能用 CompositionTarget.Rendering：在渲染回调里改滚动位置会再触发一轮渲染，
    /// 实测一次滚动会多跑上千次渲染回调，白白吃掉 CPU。
    /// </summary>
    private void EntryList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var viewer = FindListScrollViewer();
        if (viewer is null || viewer.ScrollableHeight <= 0)
        {
            return;
        }

        // 低性能模式：不做缓动，直接跳到目标位置，省掉整段动画的逐帧重绘。
        if (PerformanceMode.Enabled)
        {
            viewer.ScrollToVerticalOffset(
                Math.Clamp(viewer.VerticalOffset - e.Delta / 120.0 * WheelStep, 0, viewer.ScrollableHeight));
            e.Handled = true;
            return;
        }

        // 滚轮接手后不再关心跳转对位。
        _scrollAnchorItem = null;

        if (!ReferenceEquals(viewer, _scrollViewer) || (_scrollAnimating && !_scrollClock.IsRunning))
        {
            // 滚动条被换掉了，或者动画标记和节拍器对不上（异常后可能留下这种状态）：
            // 旧动画的起止位置不再有意义，从当前位置重新起步。
            StopScrollAnimation();
            _scrollViewer = viewer;
        }

        if (!_scrollAnimating)
        {
            _scrollCurrent = viewer.VerticalOffset;
            _scrollTarget = _scrollCurrent;
            _scrollDurationMs = ScrollDurationMs;
            StartScrollAnimation();
        }

        _scrollFrom = _scrollCurrent;
        _scrollStartTicks = Stopwatch.GetTimestamp();
        _scrollTarget = Math.Clamp(_scrollTarget - e.Delta / 120.0 * WheelStep, 0, viewer.ScrollableHeight);
        e.Handled = true;
    }

    /// <summary>动画期间的时长。滚轮用 160ms，跳转用更长的时间。</summary>
    private int _scrollDurationMs = ScrollDurationMs;

    /// <summary>平滑滚动结束后要对位的项与目标视口位置（跳转用，容差内不动）。</summary>
    private object? _scrollAnchorItem;
    private double _scrollAnchorY;

    private void OnScrollTick()
    {
        // 动画期间滚动条也可能被换掉：换了就收手，下一次滚轮会从新位置重新起步。
        var viewer = FindListScrollViewer();
        if (viewer is null || !ReferenceEquals(viewer, _scrollViewer))
        {
            StopScrollAnimation();
            return;
        }

        var elapsedMs = (Stopwatch.GetTimestamp() - _scrollStartTicks) * 1000.0 / Stopwatch.Frequency;
        var progress = Math.Clamp(elapsedMs / _scrollDurationMs, 0, 1);
        var eased = 1 - Math.Pow(1 - progress, 3);
        _scrollCurrent = _scrollFrom + (_scrollTarget - _scrollFrom) * eased;
        viewer.ScrollToVerticalOffset(_scrollCurrent);

        // 把即将进入视口的缩略图先送去后台解码，滚到图片区时界面线程不用现解，滚动才不会一顿一顿。
        PrewarmAhead(viewer);

        if (progress >= 1)
        {
            CompleteScroll();
        }
    }

    /// <summary>动画结束：停表，并把跳转目标对回视口位置。</summary>
    private void CompleteScroll()
    {
        StopScrollAnimation();
        CorrectScrollAnchor();
    }

    /// <summary>记录滚动活动：低性能模式据此在滚动期间推迟解码缩略图。</summary>
    private void EntryList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0 || e.ExtentHeightChange != 0)
        {
            ScrollActivity.Note();
        }
    }

    /// <summary>
    /// 平滑滚动结束后用实际容器位置校正一次。估算行高在 DPI 缩放下会有十几像素的累积误差，
    /// 不校正的话跳转目标可能停在视口边缘外面。修正量很小，用户看不出来。
    /// </summary>
    private void CorrectScrollAnchor()
    {
        var anchor = _scrollAnchorItem;
        // 字段可能被下一次跳转改写，回调里要用发起本次校正时的目标位置快照。
        var anchorY = _scrollAnchorY;
        _scrollAnchorItem = null;
        if (anchor is null)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var viewer = FindListScrollViewer();
            if (viewer is null)
            {
                return;
            }

            if (EntryList.ItemContainerGenerator.ContainerFromItem(anchor) is not FrameworkElement container)
            {
                return;
            }

            var y = container.TranslatePoint(new Point(0, 0), viewer).Y;
            if (Math.Abs(y - anchorY) > 1.5)
            {
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + y - anchorY);
            }
        }));
    }

    /// <summary>滚动时预取前方一点缩略图。节流到 300ms 一次，避免滑动过程中反复排队。</summary>
    private void PrewarmAhead(ScrollViewer viewer)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastAheadPrewarm).TotalMilliseconds < 300)
        {
            return;
        }

        var count = _listItems.Count;
        if (count == 0 || viewer.ExtentHeight <= viewer.ViewportHeight)
        {
            return;
        }

        _lastAheadPrewarm = now;

        // 按固定行高从顶部累加（与 EstimateOffsetOf 同一套常量），比按比例估算准：
        // 日期标题和条目卡片行高不同，按比例有时会预取到错误的区段。
        var start = 0;
        var offset = 0.0;
        var threshold = viewer.VerticalOffset - EntryRowHeight * 2;
        while (start < count && offset < threshold)
        {
            offset += _listItems[start] is DayGroup ? DayHeaderRowHeight : EntryRowHeight;
            start++;
        }

        if (start >= count)
        {
            return;
        }

        var paths = new List<string>(PrewarmCount);
        for (var index = start; index < count && paths.Count < PrewarmCount; index++)
        {
            if (_listItems[index] is ClipboardEntry { IsDeleted: false } entry &&
                (entry.Blob ?? entry.Preview) is { } name)
            {
                paths.Add(Path.Combine(AppPaths.ThumbsDir, name));
            }
        }

        QueuePrewarm(paths);
    }

    private void StartScrollAnimation()
    {
        _scrollAnimating = true;
        _scrollClock.Start();
    }

    private void StopScrollAnimation()
    {
        _scrollAnimating = false;
        _scrollClock.Stop();
    }

    /// <summary>
    /// 平滑滚动到指定位置。日历跳转用它，避免列表"啪"地瞬间跳过去。
    /// anchor 是滚动完成后要对位的列表项，anchorY 是它应该落在视口里的 Y。
    /// </summary>
    private void SmoothScrollTo(double target, int durationMs, object? anchor = null, double anchorY = 6)
    {
        var viewer = FindListScrollViewer();
        if (viewer is null)
        {
            return;
        }

        _scrollViewer = viewer;
        _scrollCurrent = viewer.VerticalOffset;
        _scrollFrom = _scrollCurrent;
        _scrollTarget = Math.Clamp(target, 0, viewer.ScrollableHeight);
        _scrollStartTicks = Stopwatch.GetTimestamp();
        _scrollDurationMs = durationMs;
        StartScrollAnimation();

        _scrollAnchorItem = anchor;
        _scrollAnchorY = anchorY;
    }

    /// <summary>
    /// 估算某个列表项距内容顶部的距离。行高固定（标题 40、条目 78），
    /// 直接累加即可，不依赖容器是否已经实化——虚拟化下也能算准。
    /// </summary>
    private double EstimateOffsetOf(object item)
    {
        var offset = 0.0;
        foreach (var entry in _listItems)
        {
            if (ReferenceEquals(entry, item))
            {
                return offset;
            }

            offset += entry is DayGroup ? DayHeaderRowHeight : EntryRowHeight;
        }

        return offset;
    }

    /// <summary>整表重排后做一次轻微淡入，展开/收起和跳转时不会"硬切"。</summary>
    private void FadeListIn()
    {
        var fade = new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        fade.Smooth();
        fade.Completed += (_, _) =>
        {
            EntryList.BeginAnimation(OpacityProperty, null);
            EntryList.Opacity = 1;
        };

        EntryList.BeginAnimation(OpacityProperty, fade);
    }

    private ScrollViewer? FindListScrollViewer()
    {
        // 缓存的 ScrollViewer 可能在列表模板重新应用后失效（主题切换、条目大量增删后虚拟化面板重建）。
        // 断开的 ScrollViewer 仍保留着旧的 ScrollableHeight，滚轮事件会作用在它身上而界面毫无反应，
        // 表现就是"滚轮失灵、只能拖滚动条"。所以每次都确认它还挂在列表下面，不在就重新找。
        if (_listScroll is not null && IsDescendantOf(_listScroll, EntryList))
        {
            return _listScroll;
        }

        // 旧引用作废，进行中的滚动动画目标位置也不再有意义，先停掉。
        StopScrollAnimation();
        _listScroll = FindVisualChild<ScrollViewer>(EntryList);
        return _listScroll;
    }

    /// <summary>沿视觉树向上找，确认 child 仍然挂在 ancestor 下面。</summary>
    private static bool IsDescendantOf(DependencyObject child, DependencyObject ancestor)
    {
        var current = VisualTreeHelper.GetParent(child);
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T typed)
            {
                return typed;
            }

            var found = FindVisualChild<T>(child);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// 判断点击源是否落在按钮上。
    /// 注意：点卡片文字时 OriginalSource 是 Run，而 Run 属于 FrameworkContentElement，
    /// 不是 Visual，直接交给 VisualTreeHelper 会抛 InvalidOperationException。
    /// </summary>
    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Button)
            {
                return true;
            }

            if (source is FrameworkContentElement content)
            {
                // Run / Paragraph 等文本元素走逻辑树向上，最终会到 TextBlock 这个 Visual。
                source = content.Parent;
                continue;
            }

            if (source is not Visual)
            {
                source = LogicalTreeHelper.GetParent(source);
                continue;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }
}
