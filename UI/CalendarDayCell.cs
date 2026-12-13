namespace OatClipboard.UI;

/// <summary>
/// 月历里的一天：上方公历日号，下方是该日的历史条数（没有记录时留空、整体灰显）。
/// 格子只在换月或重排时整体重建，本身不需要变更通知。
/// </summary>
public sealed class CalendarDayCell
{
    public CalendarDayCell(DateTime date, int count, bool isCurrentMonth)
    {
        Date = date;
        Count = count;
        IsCurrentMonth = isCurrentMonth;
    }

    public DateTime Date { get; }

    public int Day => Date.Day;

    public int Count { get; }

    /// <summary>是否属于当前显示的月份。跨月补齐的格子会淡化。</summary>
    public bool IsCurrentMonth { get; }

    public bool HasRecords => Count > 0;

    public bool IsToday => Date == DateTime.Today;

    /// <summary>第二行显示记录数。数量为 0 时用一个空格占位，保证每格高度一致。</summary>
    public string CountText => Count > 0 ? Count.ToString() : " ";
}
