using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 月历弹窗：翻月、格子生成、跳到某一天。
/// 它和列表/滚动/搜索没有共享状态，只读写 _dayCounts、_calendarMonth 这几个字段。
/// </summary>
public partial class MainWindow
{
    /// <summary>弹窗被关掉的时刻。点按钮会先被 Popup 当成外部点击关掉，紧接着才轮到 Click。</summary>
    private DateTime _calendarClosedAt = DateTime.MinValue;

    /// <summary>打开/收起月历。每次打开都回到最近有记录的月份。</summary>
    private void Calendar_Click(object sender, RoutedEventArgs e)
    {
        if (CalendarPopup.IsOpen)
        {
            CalendarPopup.IsOpen = false;
            return;
        }

        // StaysOpen=False 时点按钮先关闭、再触发 Click，这里不能立刻又打开，
        // 否则就是"点了关不上"。250ms 足够覆盖同一次点击的完整流程。
        if ((DateTime.UtcNow - _calendarClosedAt).TotalMilliseconds < 250)
        {
            return;
        }

        UpdateCalendarRange();

        // 最近有记录的月份作为默认视图；一条记录都没有时退回今天所在月。
        if (_dayCounts.Count > 0)
        {
            var latest = _dayCounts.Keys.Max();
            _calendarMonth = new DateTime(latest.Year, latest.Month, 1);
        }
        else
        {
            _calendarMonth = _calendarMaxMonth;
        }

        RebuildCalendarCells();
        AlignCalendarPopup();
        CalendarPopup.IsOpen = true;
    }

    private void CalendarPopup_Closed(object? sender, EventArgs e) => _calendarClosedAt = DateTime.UtcNow;

    /// <summary>弹窗右边缘和主面板右边缘对齐，避免朝右溢出窗口。</summary>
    private void AlignCalendarPopup()
    {
        var buttonLeft = CalendarButton.TranslatePoint(new Point(0, 0), this).X;
        var desiredLeft = Width - 12 - CalendarPopupWidth;
        CalendarPopup.HorizontalOffset = desiredLeft - buttonLeft;
    }

    private void CalendarPrev_Click(object sender, RoutedEventArgs e) => ShiftCalendarMonth(-1);

    private void CalendarNext_Click(object sender, RoutedEventArgs e) => ShiftCalendarMonth(1);

    private void ShiftCalendarMonth(int delta)
    {
        var next = _calendarMonth.AddMonths(delta);
        if (next < _calendarMinMonth || next > _calendarMaxMonth)
        {
            return;
        }

        _calendarMonth = next;
        RebuildCalendarCells();
    }

    /// <summary>点月历格子：只对有记录的日子生效，跳到那天并展开。</summary>
    private void CalendarCell_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: CalendarDayCell cell } || !cell.HasRecords)
        {
            return;
        }

        // 关键：不在 MouseUp 里同步关弹窗。销毁 Popup 会丢掉鼠标捕获，
        // WPF 会把这次 MouseUp 重新发给下面的列表卡片，表现为"点了日期却粘贴了一条记录"。
        // 推到消息循环末尾再关，同时短暂屏蔽卡片点击兜底。
        var date = cell.Date;
        _suppressClickUntil = DateTime.UtcNow.AddMilliseconds(300);
        Log.Info($"月历跳转到 {date:yyyy-MM-dd}（记录数 {cell.Count}）");
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            CalendarPopup.IsOpen = false;
            JumpToDay(date);
        }));
    }

    /// <summary>重新生成月历格子：周一为一周第一天，按需 5 或 6 行。</summary>
    private void RebuildCalendarCells()
    {
        var offset = ((int)_calendarMonth.DayOfWeek + 6) % 7;
        var daysInMonth = DateTime.DaysInMonth(_calendarMonth.Year, _calendarMonth.Month);
        var rows = (offset + daysInMonth + 6) / 7;
        var start = _calendarMonth.AddDays(-offset);

        var cells = new List<CalendarDayCell>(rows * 7);
        for (var index = 0; index < rows * 7; index++)
        {
            var date = start.AddDays(index);
            var count = _dayCounts.TryGetValue(date, out var value) ? value : 0;

            // 按年月比较：只看 Month 在跨年时会把去年 12 月和今年 12 月当成同一个月。
            var current = date.Year == _calendarMonth.Year && date.Month == _calendarMonth.Month;
            cells.Add(new CalendarDayCell(date, count, current));
        }

        _calendarCells.ReplaceAll(cells);
        UpdateCalendarHeader();
    }

    /// <summary>计算可翻月的范围，并把当前月份夹到范围内。</summary>
    private void UpdateCalendarRange()
    {
        _calendarMaxMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _calendarMinMonth = _calendarMaxMonth;

        foreach (var date in _dayCounts.Keys)
        {
            var month = new DateTime(date.Year, date.Month, 1);
            if (month < _calendarMinMonth)
            {
                _calendarMinMonth = month;
            }

            if (month > _calendarMaxMonth)
            {
                _calendarMaxMonth = month;
            }
        }

        if (_calendarMonth < _calendarMinMonth)
        {
            _calendarMonth = _calendarMinMonth;
        }
        else if (_calendarMonth > _calendarMaxMonth)
        {
            _calendarMonth = _calendarMaxMonth;
        }
    }

    private void UpdateCalendarHeader()
    {
        CalendarMonthText.Text = L10n.F("calendar.month", _calendarMonth.Year, _calendarMonth.Month);
        CalendarPrevButton.IsEnabled = _calendarMonth > _calendarMinMonth;
        CalendarNextButton.IsEnabled = _calendarMonth < _calendarMaxMonth;
    }

    private void RebuildCalendarWeekDays()
    {
        // 空格分隔的七天标签，中英文都在 L10n 里。
        _calendarWeekDays.ReplaceAll(
            L10n.T("calendar.weekdays").Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>从日历跳到某一天：只展开这一天，再平滑滚动到它的标题。</summary>
    private void JumpToDay(DateTime date)
    {
        _dayStates[date] = true;
        PersistDayStates();
        RebuildList();

        var target = _listItems.FirstOrDefault(item => item is DayGroup { Date: var day } && day == date)
                     ?? _listItems.FirstOrDefault(item =>
                         item is ClipboardEntry entry && entry.CreatedUtc.ToLocalTime().Date == date);

        if (target is null)
        {
            Log.Warn($"月历跳转失败：列表里找不到 {date:yyyy-MM-dd}");
            return;
        }

        FadeListIn();

        // 列表刚重排完还没走布局：用固定行高估算目标位置，再平滑滚过去，避免瞬间跳到别处。
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            SmoothScrollTo(EstimateOffsetOf(target) - 6, JumpScrollDurationMs, target, 6);
            EntryList.Focus();
        }));
    }
}
