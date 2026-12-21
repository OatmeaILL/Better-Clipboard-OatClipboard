using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 列表重建与按日分组：把数据、搜索、折叠状态合成 _listItems，
/// 并负责展开/收起某一天、持久化用户点过的状态。
/// </summary>
public partial class MainWindow
{
    private bool MatchesKind(ClipboardEntry entry) => PassesFilter(entry, _kindFilter, false);

    /// <summary>
    /// 分类页签与回收站的过滤。后台搜索线程也要用，所以不能依赖实例字段；
    /// 回收站只看已删除条目，其余页签一律排除已删除的。
    /// </summary>
    private static bool PassesFilter(ClipboardEntry entry, string filter, bool trashView)
    {
        if (trashView)
        {
            return entry.IsDeleted;
        }

        if (entry.IsDeleted)
        {
            return false;
        }

        return filter switch
        {
            "text" => entry.Kind is EntryKind.Text or EntryKind.RichText,
            "image" => entry.IsImageLike,
            "files" => entry.Kind == EntryKind.Files,
            "pinned" => entry.IsPinned,
            _ => true
        };
    }

    /// <summary>
    /// 当前视图是否按日期分组：置顶页签和回收站不分组，关闭开关后也不分组。
    /// 搜索时同样平铺：命中条目可能分散在很多天，逐日展开会让列表同时实化上千个容器；
    /// 平铺后行高统一，虚拟化能准确估算高度，布局成本大幅下降。
    /// </summary>
    private bool IsGrouped => _store.Settings.AutoCollapseDays &&
                              _kindFilter is not ("pinned" or "trash") &&
                              string.IsNullOrWhiteSpace(_searchText);

    /// <summary>
    /// 按当前分类、搜索和折叠状态把列表重新排一遍。
    /// 折叠的日期只放一行标题，它的条目不进列表，容器和缩略图都不会被实化。
    /// </summary>
    private void RebuildList(bool resetScroll = false)
    {
        if (!_ready)
        {
            return;
        }

        var viewer = FindListScrollViewer();
        var keepOffset = viewer?.VerticalOffset ?? 0;

        // 多选也要一起记住：只恢复单个选中，会把用户刚做的 Ctrl / Shift 多选悄悄收成单选。
        var selected = EntryList.SelectedItems.OfType<ClipboardEntry>().ToArray();

        StopScrollAnimation();

        // 先在局部列表里排好再整体替换：逐项加进绑定集合会触发成百上千次通知。
        var items = new List<object>(_store.Entries.Count);
        var positions = new List<int>(_store.Entries.Count);
        var groups = new List<DayGroup>(8);
        var searching = !string.IsNullOrWhiteSpace(_searchText);
        var query = searching ? _searchText.Trim() : string.Empty;

        // 复用已有分组对象：增量更新要靠引用比对，每次新建对象会让整表都变成"新项"。
        var existingGroups = new Dictionary<DateTime, DayGroup>();
        foreach (var previous in _listItems)
        {
            if (previous is DayGroup group)
            {
                existingGroups[group.Date] = group;
            }
        }

        void AddEntry(ClipboardEntry entry)
        {
            positions.Add(items.Count);
            items.Add(entry);
        }

        // 过滤通过时顺便把命中片段写回条目：搜索词落在正文深处时，
        // 卡片副标题改显示上下文，用户才看得出这条为什么被搜到。
        bool Passes(ClipboardEntry entry)
        {
            if (!searching)
            {
                return true;
            }

            // 后台结果就绪时只查表；还没算完（数据刚变化、刚唤出）才同步匹配兜底。
            if (_searchHits is not null && _searchHitsQuery == query)
            {
                if (!_searchHits.TryGetValue(entry, out var cached))
                {
                    return false;
                }

                entry.SearchSnippet = cached;
                return true;
            }

            var hit = MatchSearch(entry, query, _store.Settings.SearchTitleOnly);
            if (!hit.Match)
            {
                return false;
            }

            entry.SearchSnippet = hit.Snippet;
            return true;
        }

        if (_kindFilter == "trash")
        {
            // 回收站沿用移入时间倒序，不分组。
            foreach (var entry in _store.Entries
                         .Where(item => item.IsDeleted)
                         .OrderByDescending(item => item.DeletedUtc))
            {
                if (Passes(entry))
                {
                    AddEntry(entry);
                }
            }
        }
        else if (!IsGrouped)
        {
            // 不分组时沿用集合本身的顺序：置顶在前，其余按时间倒序。
            foreach (var entry in _store.Entries)
            {
                if (!entry.IsDeleted && MatchesKind(entry) && Passes(entry))
                {
                    AddEntry(entry);
                }
            }
        }
        else
        {
            var pinned = new List<ClipboardEntry>();
            var days = new Dictionary<DateTime, List<ClipboardEntry>>();

            foreach (var entry in _store.Entries)
            {
                if (entry.IsDeleted || !MatchesKind(entry) || !Passes(entry))
                {
                    continue;
                }

                // 置顶条目不参与分组，永远显示在最前面。
                if (entry.IsPinned)
                {
                    pinned.Add(entry);
                    continue;
                }

                var date = entry.CreatedUtc.ToLocalTime().Date;
                if (!days.TryGetValue(date, out var list))
                {
                    list = new List<ClipboardEntry>();
                    days[date] = list;
                }

                list.Add(entry);
            }

            foreach (var entry in pinned)
            {
                AddEntry(entry);
            }

            foreach (var (date, entries) in days.OrderByDescending(pair => pair.Key))
            {
                var group = existingGroups.TryGetValue(date, out var reused)
                    ? reused
                    : new DayGroup(date, entries);
                group.UpdateEntries(entries);
                group.IsExpanded = IsDayExpanded(date, searching);
                // 列表最上面就是它时才隐藏顶部分隔线；上面有置顶条目时仍要一条线隔开。
                group.IsFirst = items.Count == 0;
                items.Add(group);
                groups.Add(group);

                if (!group.IsExpanded)
                {
                    continue;
                }

                foreach (var entry in entries)
                {
                    AddEntry(entry);
                }
            }
        }

        // 数据变化（新复制、删除、置顶、展开/收起）走增量对齐，保留容器和滚动位置；
        // 切页、搜索、唤出这类整体变化仍用 Reset，逐项插几千条反而更慢。
        var incremental = !resetScroll && _listItems.Count > 0;
        var resetByApply = false;
        if (incremental)
        {
            // 差异大时 Apply 会自己退化成 Reset（逐项通知比整表重建还慢）。
            resetByApply = _listItems.Apply(items);
        }
        else
        {
            _listItems.ReplaceAll(items);
        }

        _entryPositions.Clear();
        _entryPositions.AddRange(positions);
        // 分组时记下每天有多少条，月历格子里要显示记录数。
        _dayCounts.Clear();
        foreach (var group in groups)
        {
            _dayCounts[group.Date] = group.Count;
        }

        _shownCount = positions.Count;

        // 重排会让选中的条目跟着列表一起重建，这里把它们找回来，键盘与批量操作不会被打断。
        var keepSelected = selected.Where(items.Contains).ToArray();
        if (keepSelected.Length > 0)
        {
            EntryList.SelectedItems.Clear();
            foreach (var item in keepSelected)
            {
                EntryList.SelectedItems.Add(item);
            }
        }

        if (viewer is not null && (!incremental || resetByApply))
        {
            // 切页、搜索和唤出面板回到顶部；其余情况留在原处。
            // Apply 退化成 Reset 时容器全部重建，滚动位置同样要重新落一次。
            var target = resetScroll ? 0 : keepOffset;
            viewer.ScrollToVerticalOffset(target);

            if (!resetScroll)
            {
                // 刚 Reset 完 extent 还没更新，直接设的偏移量可能被夹到 0（表现为"跳到别处"）。
                // 等这一轮布局完成后再落一次真实位置。
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    var current = FindListScrollViewer();
                    if (current is not null)
                    {
                        current.ScrollToVerticalOffset(Math.Min(target, current.ScrollableHeight));
                    }
                }));
            }
        }

        CalendarButton.Visibility = IsGrouped && _dayCounts.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (IsGrouped)
        {
            UpdateCalendarRange();
            if (CalendarPopup.IsOpen)
            {
                RebuildCalendarCells();
            }
        }
        else
        {
            CalendarPopup.IsOpen = false;
        }

        UpdateStatus();
        _listStale = false;
    }

    /// <summary>
    /// 数据变化后合并重建：同一轮消息里的多次变更（置顶会先删后插）只重排一次。
    /// 面板藏着时直接跳过，下次唤出会重排。
    /// </summary>
    private void QueueRebuild()
    {
        // 面板藏着时不会立刻重排，但下一次唤出必须按新数据重建。
        _listStale = true;

        if (!_ready || _rebuildQueued || !IsVisible)
        {
            // 命中集合基于旧数据，作废；下次唤出会同步重算，不会漏掉新条目。
            if (!string.IsNullOrWhiteSpace(_searchText))
            {
                _searchHits = null;
            }

            return;
        }

        // 搜索中数据变了：命中集合作废，后台重算后再重建，界面线程不做全文扫描。
        if (!string.IsNullOrWhiteSpace(_searchText))
        {
            // 命中集合立刻作废，避免下一次重建拿旧结果过滤新数据。
            _searchHits = null;

            // 批量操作（批量置顶 / 删除 / 导入）会连续发很多次集合通知，
            // 合并成一拍再重算，避免 N 次全量后台扫描。
            if (_searchRestartPending)
            {
                return;
            }

            _searchRestartPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _searchRestartPending = false;
                if (_ready && IsVisible && !string.IsNullOrWhiteSpace(_searchText))
                {
                    StartBackgroundSearch(_searchText.Trim(), resetScroll: false);
                }
            }));
            return;
        }

        _rebuildQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _rebuildQueued = false;
            if (IsVisible)
            {
                RebuildList();
            }
        }));
    }

    /// <summary>从设置里恢复用户点过的展开状态。只认最近 60 天，更早的直接忽略。</summary>
    private void LoadDayStates()
    {
        var cutoff = DateTime.Today.AddDays(-60);
        foreach (var (key, expanded) in _store.Settings.DayStates)
        {
            if (DateTime.TryParseExact(
                    key,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date) &&
                date >= cutoff &&
                date <= DateTime.Today)
            {
                _dayStates[date] = expanded;
            }
        }
    }

    /// <summary>
    /// 把展开状态同步到设置对象，落盘交给 500ms 的合并定时器。
    /// 点标题时同步写盘实测要 4–60ms，会让展开动作明显迟滞；折叠状态本身也不是关键数据。
    /// </summary>
    private void PersistDayStates()
    {
        var states = _store.Settings.DayStates;
        states.Clear();

        var cutoff = DateTime.Today.AddDays(-60);
        foreach (var (date, expanded) in _dayStates)
        {
            if (date >= cutoff && date <= DateTime.Today)
            {
                states[date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)] = expanded;
            }
        }

        // 连续点几个日期只写一次盘。
        _dayStateSaveTimer.Stop();
        _dayStateSaveTimer.Start();
    }

    /// <summary>
    /// 某一天是否展开。搜索时临时全部展开，命中的旧记录才看得见；
    /// 搜索一结束就回到用户自己点过的状态，没有私自展开的日子照旧折叠。
    /// </summary>
    private bool IsDayExpanded(DateTime date, bool searching)
    {
        if (searching)
        {
            return true;
        }

        return _dayStates.TryGetValue(date, out var expanded) ? expanded : date == DateTime.Today;
    }

    /// <summary>点日期标题：展开或收起这一天。点一下才加载，其他日期不动。</summary>
    private void DayHeader_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void DayHeader_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // 搜索期间所有日期都临时展开着，这时候点标题没有意义，等搜索结束再按用户的点法折叠。
        if (!string.IsNullOrWhiteSpace(_searchText))
        {
            e.Handled = true;
            return;
        }

        if (sender is FrameworkElement { DataContext: DayGroup group })
        {
            ToggleDay(group);
        }

        e.Handled = true;
    }

    /// <summary>日期标题右键：快速折叠全部 / 只展开今天 / 展开最近 7 天 / 全部展开。</summary>
    private void DayHeader_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement target || !IsGrouped)
        {
            return;
        }

        var menu = new ContextMenu
        {
            Style = (Style)FindResource("ContextMenuStyle"),
            PlacementTarget = target,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse
        };

        menu.Items.Add(CreateMenuItem(L10n.T("day.collapseAll"), () => ApplyDayState(_ => false)));
        menu.Items.Add(CreateMenuItem(L10n.T("day.onlyToday"), () => ApplyDayState(date => date == DateTime.Today)));
        menu.Items.Add(CreateMenuItem(L10n.T("day.expand7"), () =>
        {
            var cutoff = DateTime.Today.AddDays(-6);
            ApplyDayState(date => date >= cutoff);
        }));
        menu.Items.Add(CreateMenuItem(L10n.T("day.expandAll"), () => ApplyDayState(_ => true)));
        menu.IsOpen = true;
    }

    /// <summary>按谓词批量设置已知日期的展开状态并重排（保持列表顶部）。</summary>
    private void ApplyDayState(Func<DateTime, bool> predicate)
    {
        if (!IsGrouped)
        {
            return;
        }

        foreach (var date in _dayCounts.Keys)
        {
            _dayStates[date] = predicate(date);
        }

        PersistDayStates();
        RebuildList(resetScroll: true);
        FadeListIn();
        RefreshFileStatesInBackground();
    }

    /// <summary>
    /// 展开或收起这一天。展开/收起只改变标题下方的内容，标题本身要留在屏幕原处，
    /// 否则用户会觉得列表"跳到了别的已展开日期"。重排后按行高把标题对回原来的位置。
    /// </summary>
    private void ToggleDay(DayGroup group)
    {
        var viewer = FindListScrollViewer();
        double? anchorY = null;
        if (viewer is not null &&
            EntryList.ItemContainerGenerator.ContainerFromItem(group) is FrameworkElement container)
        {
            anchorY = container.TranslatePoint(new Point(0, 0), viewer).Y;
        }

        _dayStates[group.Date] = !group.IsExpanded;
        PersistDayStates();
        RebuildList();

        // 焦点已经在列表里就不用再切一次。Focus 会同步触发布局（实测能到 68ms），
        // 而且只在焦点跑到搜索框等控件上时才需要，所以排到布局完成后再切。
        if (!EntryList.IsKeyboardFocusWithin)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => EntryList.Focus()));
        }

        FadeListIn();

        // 刚展开的这一天可能带着文件条目，立刻补一次状态检查（5 秒节流会挡住重复唤出的扫描）。
        RefreshFileStatesInBackground();

        if (anchorY is not { } targetY)
        {
            return;
        }

        var date = group.Date;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var v = FindListScrollViewer();
            if (v is null)
            {
                return;
            }

            var item = _listItems.FirstOrDefault(i => i is DayGroup g && g.Date == date);
            if (item is null)
            {
                return;
            }

            // 标题一定还在视口里，容器已实化，直接用实测位置对位，不受行高估算误差影响。
            var newY = EntryList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container
                ? container.TranslatePoint(new Point(0, 0), v).Y
                : EstimateOffsetOf(item) - v.VerticalOffset;

            v.ScrollToVerticalOffset(Math.Clamp(v.VerticalOffset + newY - targetY, 0, v.ScrollableHeight));
        }));
    }
}
