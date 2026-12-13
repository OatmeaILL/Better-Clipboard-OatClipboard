using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OatClipboard.UI;

/// <summary>
/// 支持整体替换的集合：先改底层列表，最后只发一次 Reset 通知。
/// 逐项 Add 会让 ListBox 处理 N 次 CollectionChanged（每次都维护一遍索引和容器），
/// 搜索时所有日期临时展开、上千条一起进列表，逐项通知能明显拖慢那一帧。
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    /// <summary>差异超过这个数就整表 Reset，逐项通知反而更慢。</summary>
    private const int ResetThreshold = 8;

    /// <summary>用给定序列替换全部内容。调用方必须在界面线程。</summary>
    public void ReplaceAll(IReadOnlyList<T> items)
    {
        Items.Clear();
        for (var index = 0; index < items.Count; index++)
        {
            Items.Add(items[index]);
        }

        // 不调用 base.Clear()/Add()：那会逐项发通知。这里手工发一次 Reset 就够，
        // Count 与索引器要一起通知，否则绑定读到的是旧值。
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>
    /// 增量对齐：只对差异发插入/移除通知，让列表保持已有容器和滚动位置。
    /// 新复制一条、删一条这种变化不该让整个列表 Reset 一次（深滚动时要多花 30–50ms 重新布局）。
    ///
    /// 差异超过 <see cref="ResetThreshold"/> 时直接整表 Reset：逐项通知每次都要维护
    /// ItemContainerGenerator 的索引，展开一天 25 条实测要 187ms，整表 Reset 只要 2ms 左右。
    /// 返回 true 表示已经退化成 Reset，调用方需要重新对齐滚动位置。
    /// </summary>
    public bool Apply(IReadOnlyList<T> items)
    {
        // 按引用比对：条目如果哪天重写了 Equals，也不能把"内容相同"当成同一行。
        var keep = new HashSet<T>(items, ReferenceComparer.Instance);
        var retained = 0;
        foreach (var item in Items)
        {
            if (keep.Contains(item))
            {
                retained++;
            }
        }

        var delta = (Items.Count - retained) + (items.Count - retained);
        if (delta > ResetThreshold)
        {
            ReplaceAll(items);
            return true;
        }

        for (var index = Items.Count - 1; index >= 0; index--)
        {
            if (!keep.Contains(Items[index]))
            {
                RemoveAtItem(index);
            }
        }

        for (var index = 0; index < items.Count; index++)
        {
            var desired = items[index];
            if (index < Items.Count && ReferenceEquals(Items[index], desired))
            {
                continue;
            }

            var existing = IndexOfReference(desired, index + 1);
            if (existing >= 0)
            {
                var moved = Items[existing];
                RemoveAtItem(existing);
                InsertAtItem(index, moved);
            }
            else
            {
                InsertAtItem(index, desired);
            }
        }

        return false;
    }

    private int IndexOfReference(T item, int start)
    {
        for (var index = start; index < Items.Count; index++)
        {
            if (ReferenceEquals(Items[index], item))
            {
                return index;
            }
        }

        return -1;
    }

    private void InsertAtItem(int index, T item)
    {
        Items.Insert(index, item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index));
    }

    private void RemoveAtItem(int index)
    {
        var item = Items[index];
        Items.RemoveAt(index);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, item, index));
    }

    private sealed class ReferenceComparer : IEqualityComparer<T>
    {
        public static readonly ReferenceComparer Instance = new();

        public bool Equals(T? x, T? y) => ReferenceEquals(x, y);

        public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
