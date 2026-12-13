using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OatClipboard.Core;

/// <summary>
/// 同一个自然日（本地时间）的一批条目。
/// 分组只决定界面上怎么摆放，条目本身始终留在 <see cref="HistoryStore"/> 里，不会被复制或移动。
/// 折叠的日期在列表里只占一行标题，条目不实化，缩略图也就不会解码，滚动时内存不再随历史长度上涨。
/// </summary>
public sealed class DayGroup : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isFirst;
    private IReadOnlyList<ClipboardEntry> _entries;

    public DayGroup(DateTime date, IReadOnlyList<ClipboardEntry> entries)
    {
        Date = date;
        _entries = entries;
    }

    /// <summary>这一天的日期（本地时间零点）。</summary>
    public DateTime Date { get; }

    /// <summary>这一天的全部条目，按复制时间倒序。</summary>
    public IReadOnlyList<ClipboardEntry> Entries => _entries;

    public int Count => _entries.Count;

    /// <summary>
    /// 是否是列表里的第一个分组。第一组不画顶部分隔线，免得列表最上面多出一条。
    /// 重建分组时由 MainWindow 设置。
    /// </summary>
    public bool IsFirst
    {
        get => _isFirst;
        set
        {
            if (_isFirst == value)
            {
                return;
            }

            _isFirst = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 列表重建时复用同一个分组对象，只更新条目集合与计数。
    /// 新建对象会让增量更新无从比对，整表 Reset 的代价又回来了。
    /// </summary>
    public void UpdateEntries(IReadOnlyList<ClipboardEntry> entries)
    {
        _entries = entries;
        OnPropertyChanged(nameof(Entries));
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountText));
        // 跨零点或切换语言后标题会变，顺手通知一次。
        OnPropertyChanged(nameof(Title));
    }

    /// <summary>是否展开。折叠时列表里只放标题行。</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            OnPropertyChanged();
        }
    }

    /// <summary>标题：今天 / 昨天 / 月日；不是今年的日期带上年份，免得不同年份的同一天撞在一起。</summary>
    public string Title
    {
        get
        {
            var today = DateTime.Today;
            if (Date == today)
            {
                return L10n.T("day.today");
            }

            if (Date == today.AddDays(-1))
            {
                return L10n.T("day.yesterday");
            }

            return Date.Year == today.Year
                ? L10n.F("day.date", Date.Month, Date.Day)
                : L10n.F("day.dateYear", Date.Year, Date.Month, Date.Day);
        }
    }

    public string CountText => L10n.NF(Count, "day.count.one", "day.count", Count);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
