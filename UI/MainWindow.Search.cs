using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 搜索：匹配、命中片段、后台全量扫描，以及搜索框的展开与收起。
/// 命中的条目仍由 RebuildList 统一排版，这里只负责算出"哪些条目命中、片段是什么"。
/// </summary>
public partial class MainWindow
{
    /// <summary>搜索全文扫描上限。再长就只匹配标题与预览，避免每次按键都扫整篇。</summary>
    private const int SearchTextLimit = 50000;

    /// <summary>命中片段在命中词两侧各保留多少字符。</summary>
    private const int SnippetRadius = 18;

    /// <summary>一次搜索判定的结果：是否命中；正文或路径命中时附带上下文，null 表示标题已能说明。</summary>
    private readonly record struct SearchHit(bool Match, string? Snippet);

    /// <summary>匹配标题、副标题、正文和文件路径，并在命中深处时给出一小段上下文。</summary>
    private static SearchHit MatchSearch(ClipboardEntry entry, string query, bool titleOnly)
    {
        if (entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            entry.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return new SearchHit(true, null);
        }

        if (titleOnly)
        {
            return new SearchHit(false, null);
        }

        if (entry.Text is { Length: <= SearchTextLimit } text)
        {
            var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
            {
                return new SearchHit(true, BuildSnippet(text, index, query.Length));
            }
        }

        if (entry.Files is { } files)
        {
            foreach (var path in files)
            {
                var index = path.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (index >= 0)
                {
                    return new SearchHit(true, BuildSnippet(path, index, query.Length));
                }
            }
        }

        return new SearchHit(false, null);
    }

    /// <summary>截命中词前后各一小段，压掉换行；两端被截断的地方补省略号。</summary>
    private static string BuildSnippet(string source, int index, int length)
    {
        var start = Math.Max(0, index - SnippetRadius);
        var end = Math.Min(source.Length, index + length + SnippetRadius);
        var builder = new StringBuilder(end - start + 2);

        if (start > 0)
        {
            builder.Append('…');
        }

        for (var i = start; i < end; i++)
        {
            var ch = source[i];
            builder.Append(ch is '\r' or '\n' or '\t' ? ' ' : ch);
        }

        if (end < source.Length)
        {
            builder.Append('…');
        }

        return builder.ToString();
    }

    /// <summary>清空搜索时抹掉残留的命中片段，副标题恢复成正常摘要。</summary>
    private void ClearSearchSnippets()
    {
        foreach (var entry in _store.Entries)
        {
            entry.SearchSnippet = null;
        }
    }


    /// <summary>每次打开面板都回到"只露搜索图标"的初始状态。</summary>
    private void ResetSearch()
    {
        _searchExpanded = false;

        SearchHost.BeginAnimation(WidthProperty, null);
        SearchHost.Width = SearchCollapsedWidth;
        SearchInputArea.BeginAnimation(OpacityProperty, null);
        SearchInputArea.Opacity = 0;

        if (!string.IsNullOrEmpty(SearchBox.Text))
        {
            // 列表要恢复成完整内容，这次清空是抑制重建的，得手动标记为过期。
            _listStale = true;

            // 清空搜索会触发一次过滤重排，但紧接着 RefreshEntries 还要重排一遍，省掉这一次。
            _suppressSearchRebuild = true;
            try
            {
                SearchBox.Text = string.Empty;
            }
            finally
            {
                _suppressSearchRebuild = false;
            }
        }

        ClearSearchButton.Visibility = Visibility.Collapsed;
    }

    private void SearchToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_searchExpanded)
        {
            CollapseSearch();
        }
        else
        {
            ExpandSearch();
        }
    }

    private void ExpandSearch()
    {
        if (_searchExpanded)
        {
            SearchBox.Focus();
            return;
        }

        _searchExpanded = true;
        AnimateSearchWidth(SearchExpandedWidth, () => SearchBox.Focus());
        FadeSearchInput(1);
    }

    private void CollapseSearch()
    {
        if (!_searchExpanded)
        {
            return;
        }

        _searchExpanded = false;

        // 收起时一并清空，避免出现"看不见输入框但列表仍在过滤"的困惑。
        if (!string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
        }

        FadeSearchInput(0);
        AnimateSearchWidth(SearchCollapsedWidth, null);
        FocusList();
    }

    /// <summary>宽度动画结束后务必清掉动画并落到目标值，否则后续状态会读到动画中间值。</summary>
    private void AnimateSearchWidth(double target, Action? onCompleted)
    {
        var animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        animation.Smooth();

        animation.Completed += (_, _) =>
        {
            SearchHost.BeginAnimation(WidthProperty, null);
            SearchHost.Width = target;
            onCompleted?.Invoke();
        };

        SearchHost.BeginAnimation(WidthProperty, animation);
    }

    private void FadeSearchInput(double target)
    {
        var animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(target > 0 ? 170 : 90))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        animation.Smooth();

        animation.Completed += (_, _) =>
        {
            SearchInputArea.BeginAnimation(OpacityProperty, null);
            SearchInputArea.Opacity = target;
        };

        SearchInputArea.BeginAnimation(OpacityProperty, animation);
    }


    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchText = SearchBox.Text;
        SearchQuery = _searchText.Trim();
        ClearSearchButton.Visibility = string.IsNullOrEmpty(_searchText) ? Visibility.Collapsed : Visibility.Visible;

        if (string.IsNullOrEmpty(_searchText))
        {
            // 搜索结束时命中片段要一起清掉，否则副标题会停在搜索结果上。
            _searchHits = null;
            _searchHitsQuery = string.Empty;
            ClearSearchSnippets();
        }

        if (!_ready || _suppressSearchRebuild)
        {
            return;
        }

        // 每敲一个键就全量过滤太贵：最多上千条 × 每条 5 万字符的 Contains。
        // 加防抖，清空搜索时立刻生效不用等。
        _searchTimer.Stop();
        if (string.IsNullOrEmpty(_searchText))
        {
            ApplySearch();
            return;
        }

        _searchTimer.Start();
    }

    private void ApplySearch()
    {
        var query = _searchText.Trim();
        if (query.Length == 0)
        {
            _searchHits = null;
            _searchHitsQuery = string.Empty;

            // 有搜索词时所有命中日期临时展开；清空后自动回到用户自己点过的折叠状态。
            RebuildList(resetScroll: true);
            FocusFirstEntry();
            return;
        }

        StartBackgroundSearch(query, resetScroll: true);
    }

    /// <summary>
    /// 全文扫描放后台：最坏是上千条 × 每条 5 万字符，界面线程同步跑会掉好几帧。
    /// 算完再把命中集合交给界面线程，RebuildList 只做查表和排版。
    /// </summary>
    private void StartBackgroundSearch(string query, bool resetScroll)
    {
        var generation = ++_searchGeneration;
        var snapshot = _store.Entries.ToArray();
        var titleOnly = _store.Settings.SearchTitleOnly;

        // 标题/副标题的懒解析缓存不是线程安全的，先在界面线程解析完，后台只读。
        foreach (var entry in snapshot)
        {
            _ = entry.Title;
            _ = entry.Subtitle;
        }

        _searchHits = null;

        _ = Task.Run(() =>
        {
            Dictionary<ClipboardEntry, string?> hits;
            try
            {
                // 命中集合不按页签 / 回收站裁剪：切换页签时只在显示层过滤，
                // 否则从"文本"或"回收站"搜完切到其它页签会漏掉命中。
                hits = new Dictionary<ClipboardEntry, string?>(snapshot.Length);
                foreach (var entry in snapshot)
                {
                    var hit = MatchSearch(entry, query, titleOnly);
                    if (hit.Match)
                    {
                        hits[entry] = hit.Snippet;
                    }
                }
            }
            catch (Exception ex)
            {
                // 后台算失败不能把搜索卡死：作废集合，让界面退回同步匹配。
                Log.Error("后台搜索失败，改回同步匹配", ex);
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (generation == _searchGeneration)
                    {
                        _searchHits = null;
                        RebuildList(resetScroll);
                    }
                }));
                return;
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                // 搜索词已经变了就丢弃这次结果，别让慢的旧任务覆盖新查询。
                if (generation != _searchGeneration || _searchText.Trim() != query)
                {
                    return;
                }

                _searchHits = hits;
                _searchHitsQuery = query;
                RebuildList(resetScroll);
                FocusFirstEntry();
            }));
        });
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

    /// <summary>设置里的搜索范围变化后由 App 调用：重新执行当前搜索。</summary>
    public void RefreshSearch()
    {
        if (!string.IsNullOrWhiteSpace(_searchText))
        {
            ApplySearch();
        }
    }

}
