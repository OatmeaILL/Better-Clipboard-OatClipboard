using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Interop;
using System.Windows.Threading;
using OatClipboard.Core;

namespace OatClipboard.UI;

public partial class MainWindow : Window
{
    private const double DefaultHeight = 560;
    private const double EnterOffset = 10;

    /// <summary>面板打开时后台预热的缩略图张数，够一屏多一点即可。</summary>
    private const int PrewarmCount = 24;

    /// <summary>不贴边时的退场位移，只移动一小段再淡出。</summary>
    private const double SinkOffset = 14;

    /// <summary>与工作区边缘距离小于这个值就认为"贴边"，退场改为向该方向滑出。</summary>
    private const double EdgeThreshold = 24;

    /// <summary>滑出屏幕时多走的余量，避免残影留在边上。</summary>
    private const double EdgeGap = 8;

    private const int ScreenMargin = 4;

    private readonly HistoryStore _store;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _searchTimer;

    /// <summary>面板开着跨过零点时，按新日期重排分组。</summary>
    private readonly DispatcherTimer _dayRolloverTimer;

    /// <summary>折叠状态的合并落盘定时器，避免每次点标题都同步写盘。</summary>
    private readonly DispatcherTimer _dayStateSaveTimer;
    private readonly TranslateTransform _panelShift = new();

    /// <summary>滚动节拍器：后台按显示器刷新率推进缓动，避免 WM_TIMER 的 15.6ms 上限。</summary>
    private readonly ScrollClock _scrollClock;

    /// <summary>列表里实际摆放的东西：日期分组标题或条目本身，按显示顺序排列。</summary>
    private readonly BulkObservableCollection<object> _listItems = new();

    /// <summary>
    /// <see cref="_listItems"/> 里哪些位置是条目（跳过日期标题），
    /// 键盘上下键和数字键都靠它换算成"第几条记录"。
    /// </summary>
    private readonly List<int> _entryPositions = new();

    /// <summary>用户点过的日期状态。键是日期，值是展开还是折叠；没点过的日期默认只有今天展开。</summary>
    private readonly Dictionary<DateTime, bool> _dayStates = new();

    /// <summary>每个自然日的历史条数，月历格子里显示记录数用。</summary>
    private readonly Dictionary<DateTime, int> _dayCounts = new();

    /// <summary>月历当前显示的格子。换月或数据变化时整体替换。</summary>
    private readonly BulkObservableCollection<CalendarDayCell> _calendarCells = new();

    /// <summary>月历表头的星期标签，跟随界面语言。</summary>
    private readonly BulkObservableCollection<string> _calendarWeekDays = new();

    /// <summary>月历当前显示的月份（该月 1 日）。</summary>
    private DateTime _calendarMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    /// <summary>可翻到的月份范围：最早有记录的月 ~ 今天所在月。</summary>
    private DateTime _calendarMinMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    private DateTime _calendarMaxMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);

    /// <summary>月历弹窗宽度，用于和主面板右边缘对齐。</summary>
    private const double CalendarPopupWidth = 268;

    /// <summary>已经排了一次重建、还没执行。同一轮消息里的多次数据变更合并成一次重排。</summary>
    private bool _rebuildQueued;

    /// <summary>清空搜索时抑制那一次过滤重建：紧接着的 RefreshEntries 会重排一遍。</summary>
    private bool _suppressSearchRebuild;

    /// <summary>上一次后台检查源文件状态的时刻，短时间内重复唤出面板不再扫盘。</summary>
    private DateTime _lastFileScan = DateTime.MinValue;

    /// <summary>跨零点检测用：上一次看到的本地日期。</summary>
    private DateTime _lastDay = DateTime.Today;

    /// <summary>上一次滚动时预取后续缩略图的时刻。</summary>
    private DateTime _lastAheadPrewarm = DateTime.MinValue;

    /// <summary>当前列表里的条目数（不含日期标题）。</summary>
    private int _shownCount;

    /// <summary>
    /// 列表内容是否已落后于数据。数据、折叠策略或搜索词变了必须重建；
    /// 没变时唤出面板只把滚动拉回顶部并重算相对时间，省掉一次整表替换与容器重建。
    /// </summary>
    private bool _listStale = true;

    /// <summary>已打开的子窗口，键是"类型:条目 id"，用于避免同一预览重复弹窗。</summary>
    private readonly Dictionary<string, Window> _childWindows = new();

    /// <summary>图片条目写回剪贴板时正在后台解码，避免连点重复触发。</summary>
    private bool _writeBackPending;

    /// <summary>缩略图预取是否已有一批在跑（同一时间只允许一批，避免快速滚动时任务堆积）。</summary>
    private int _prewarmRunning;

    /// <summary>备注编辑层当前针对的条目。</summary>
    private ClipboardEntry? _noteTarget;

    private string _kindFilter = "all";
    private string _searchText = string.Empty;

    /// <summary>后台搜索算出的命中集合（键是条目，值是命中片段）。null 表示还没算完。</summary>
    private Dictionary<ClipboardEntry, string?>? _searchHits;

    /// <summary>命中集合对应的搜索词。搜索词一变就作废，避免用旧结果过滤新查询。</summary>
    private string _searchHitsQuery = string.Empty;

    /// <summary>后台搜索的代次。只允许最新一代回填，防止慢的旧任务覆盖新结果。</summary>
    private int _searchGeneration;

    /// <summary>数据变化后已排了一次搜索重算，同一轮里的后续集合通知直接合并掉。</summary>
    private bool _searchRestartPending;
    private bool _ready;
    private bool _isHiding;
    private bool _suppressAutoHide;

    /// <summary>是否允许真正关闭窗口。只有 App 退出流程会置位。</summary>
    private bool _allowClose;

    private bool _fileStateRunning;

    /// <summary>滚轮平滑滚动：目标位置、当前画面位置、动画起点。</summary>
    private ScrollViewer? _listScroll;

    /// <summary>当前这次滚动动画是作用在哪个滚动条上的；它被换掉后动画要作废。</summary>
    private ScrollViewer? _scrollViewer;

    private double _scrollTarget;
    private double _scrollCurrent;
    private double _scrollFrom;
    private long _scrollStartTicks;
    private bool _scrollAnimating;

    /// <summary>打开面板前的前台窗口，粘贴时把焦点还回去。</summary>
    private IntPtr _targetWindow;

    private const double SearchCollapsedWidth = 26;
    private const double SearchExpandedWidth = 250;
    private const double IndicatorWidth = 18;
    private bool _searchExpanded;

    /// <summary>当前选中的分类页签，指示条跟随它移动。</summary>
    private RadioButton? _currentTab;
    private bool _indicatorPending;

    /// <summary>当前是否在回收站视图，卡片模板用它隐藏置顶按钮。</summary>
    public static readonly DependencyProperty IsTrashViewProperty =
        DependencyProperty.Register(nameof(IsTrashView), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    public bool IsTrashView
    {
        get => (bool)GetValue(IsTrashViewProperty);
        private set => SetValue(IsTrashViewProperty, value);
    }

    /// <summary>卡片模板里的置顶按钮提示，跟随界面语言。</summary>
    public static readonly DependencyProperty PinTooltipProperty =
        DependencyProperty.Register(nameof(PinTooltip), typeof(string), typeof(MainWindow), new PropertyMetadata(string.Empty));

    /// <summary>卡片模板里的更多按钮提示，跟随界面语言。</summary>
    public static readonly DependencyProperty MoreTooltipProperty =
        DependencyProperty.Register(nameof(MoreTooltip), typeof(string), typeof(MainWindow), new PropertyMetadata(string.Empty));

    public string PinTooltip
    {
        get => (string)GetValue(PinTooltipProperty);
        set => SetValue(PinTooltipProperty, value);
    }

    public string MoreTooltip
    {
        get => (string)GetValue(MoreTooltipProperty);
        set => SetValue(MoreTooltipProperty, value);
    }

    /// <summary>当前搜索词，供卡片模板高亮命中片段（空串表示不搜索）。</summary>
    public static readonly DependencyProperty SearchQueryProperty =
        DependencyProperty.Register(nameof(SearchQuery), typeof(string), typeof(MainWindow), new PropertyMetadata(string.Empty));

    public string SearchQuery
    {
        get => (string)GetValue(SearchQueryProperty);
        private set => SetValue(SearchQueryProperty, value);
    }

    public MainWindow(HistoryStore store)
    {
        InitializeComponent();

        _store = store;
        DataContext = store;

        // 列表内容由 RebuildList 手工摆放（日期标题和条目混排），不再直接绑定条目集合。
        EntryList.ItemsSource = _listItems;
        CalendarCells.ItemsSource = _calendarCells;
        CalendarWeekDays.ItemsSource = _calendarWeekDays;

        // 折叠状态不是关键数据：连续点几个日期只落一次盘，点击瞬间不阻塞在文件 IO 上。
        _dayStateSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _dayStateSaveTimer.Tick += (_, _) =>
        {
            _dayStateSaveTimer.Stop();
            _store.Settings.Save();
        };

        // 滚动由后台高精度时钟推进；它只在动画期间工作，结束立即停表。
        _scrollClock = new ScrollClock(Dispatcher, () => new WindowInteropHelper(this).Handle, OnScrollTick);
        Closed += (_, _) =>
        {
            _scrollClock.Dispose();

            // 合并落盘还没到点就退出时，最后这次折叠状态不能丢。
            if (_dayStateSaveTimer.IsEnabled)
            {
                _dayStateSaveTimer.Stop();
                _store.Settings.Save();
            }
        };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            UndoButton.Visibility = Visibility.Collapsed;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            UpdateStatus();
        };

        // 搜索防抖：停止输入 180ms 后才真正过滤一次。
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            ApplySearch();
        };

        // 面板可能一直开着跨过零点，分组要跟着换日期，否则"今天"还停在昨天。
        // 一分钟检查一次本地日期，只有真的跨天才重排。
        _dayRolloverTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _dayRolloverTimer.Tick += (_, _) =>
        {
            var today = DateTime.Today;
            if (today == _lastDay)
            {
                // 面板一直开着时，"x 分钟前"也要跟着走；只在可见时刷新，隐藏时不做无用功。
                if (IsVisible)
                {
                    RefreshRelativeTimes();
                }

                return;
            }

            _lastDay = today;
            Log.Info($"日期已跨天，分组按 {today:yyyy-MM-dd} 重排");
            QueueRebuild();
        };
        _dayRolloverTimer.Start();

        // 面板开着时新复制的内容要立刻出现在列表里；藏着的时候不用白排一遍，唤出时会重排。
        // 置顶这类操作会先删后插、连发两次集合通知，合并重建只排一次。
        store.EntriesChanged += (_, _) => QueueRebuild();
        store.EntryStateChanged += QueueRebuild;

        _ready = true;
        LoadDayStates();
        ApplyLanguage();
        UpdateStatus();
    }

    /// <summary>语言切换后由 App 调用：刷新文案、清掉条目上的本地化缓存并重建列表。</summary>
    public void RefreshLanguage()
    {
        ApplyLanguage();

        foreach (var entry in _store.Entries)
        {
            entry.InvalidateLocalizedText();
        }

        RebuildList();
    }

    /// <summary>
    /// 启动空闲时预热：趁界面空闲先把列表排好，第一次唤出时不必再跑一遍分组/过滤。
    /// 预热之后数据若有变化，QueueRebuild 会把 _listStale 置回 true，唤出时照常重建。
    /// </summary>
    internal void Prewarm()
    {
        if (_ready && _listStale)
        {
            RebuildList(resetScroll: true);
        }
    }

    /// <summary>设置里的"自动折叠旧日期"开关变了：忘掉用户点过的状态，按新设置重排。</summary>
    public void RefreshDayGrouping()
    {
        _dayStates.Clear();
        PersistDayStates();

        // 折叠策略变了，即使这次不重排，下次唤出也要按新设置重建。
        _listStale = true;

        // 面板藏着时不用白排一遍，下次唤出 RefreshEntries 会按新设置重排。
        if (IsVisible)
        {
            RebuildList(resetScroll: true);
        }
    }

    /// <summary>把窗口里所有静态控件文案按当前语言重新赋一遍。</summary>
    private void ApplyLanguage()
    {
        Title = L10n.T("app.title");

        SearchToggleButton.ToolTip = L10n.T("tip.search");
        SearchPlaceholder.Text = L10n.T("search.placeholder");
        ClearSearchButton.ToolTip = L10n.T("tip.clearSearch");
        SettingsButton.ToolTip = L10n.T("tip.settings");
        ClearAllButton.ToolTip = L10n.T("tip.clearAll");
        CloseButton.ToolTip = L10n.T("tip.close");

        TabAll.ToolTip = L10n.T("tab.all");
        TabText.ToolTip = L10n.T("tab.text");
        TabImage.ToolTip = L10n.T("tab.image");
        TabFiles.ToolTip = L10n.T("tab.files");
        TabPinned.ToolTip = L10n.T("tab.pinned");
        TabTrash.ToolTip = L10n.T("tab.trash");

        PinTooltip = L10n.T("card.pin");
        MoreTooltip = L10n.T("card.more");

        CalendarButton.ToolTip = L10n.T("tip.calendar");
        CalendarPrevButton.ToolTip = L10n.T("calendar.prevMonth");
        CalendarNextButton.ToolTip = L10n.T("calendar.nextMonth");
        RebuildCalendarWeekDays();
        UpdateCalendarHeader();

        ConfirmCancel.Content = L10n.T("confirm.cancel");
        SetConfirmText();
        UndoButton.Content = L10n.T("toast.undo");
        NoteTitle.Text = L10n.T("note.title");
        NoteHint.Text = L10n.T("note.hint");
        NoteCancel.Content = L10n.T("confirm.cancel");
        NoteOk.Content = L10n.T("note.ok");
        ApplyAccessibility();
    }

    /// <summary>屏幕阅读器读不出 ToolTip，主要控件单独给一个跟随语言的名称。</summary>
    private void ApplyAccessibility()
    {
        AutomationProperties.SetName(SearchToggleButton, L10n.T("tip.search"));
        AutomationProperties.SetName(ClearSearchButton, L10n.T("tip.clearSearch"));
        AutomationProperties.SetName(SettingsButton, L10n.T("tip.settings"));
        AutomationProperties.SetName(ClearAllButton, L10n.T("tip.clearAll"));
        AutomationProperties.SetName(CloseButton, L10n.T("tip.close"));
        AutomationProperties.SetName(CalendarButton, L10n.T("tip.calendar"));
        AutomationProperties.SetName(CalendarPrevButton, L10n.T("calendar.prevMonth"));
        AutomationProperties.SetName(CalendarNextButton, L10n.T("calendar.nextMonth"));
        AutomationProperties.SetName(EntryList, L10n.T("a11y.history"));
        AutomationProperties.SetName(SearchBox, L10n.T("search.placeholder"));

        foreach (var tab in new[] { TabAll, TabText, TabImage, TabFiles, TabPinned, TabTrash })
        {
            AutomationProperties.SetName(tab, tab.ToolTip as string ?? string.Empty);
        }
    }

    /// <summary>按当前视图设置清空确认层的标题、正文与按钮文字。</summary>
    private void SetConfirmText()
    {
        if (IsTrashView)
        {
            ConfirmTitle.Text = L10n.T("confirm.trashTitle");
            ConfirmBody.Text = L10n.T("confirm.trashBody");
            ConfirmOk.Content = L10n.T("confirm.trashOk");
        }
        else
        {
            ConfirmTitle.Text = L10n.T("confirm.clearTitle");
            ConfirmBody.Text = L10n.T("confirm.clearBody");
            ConfirmOk.Content = L10n.T("confirm.clearOk");
        }
    }

    /// <summary>DWMWA_WINDOW_CORNER_PREFERENCE，Win11 起支持。</summary>
    private const int WindowCornerPreference = 33;

    /// <summary>DWMWA_TRANSITIONS_FORCEDISABLED：关掉 DWM 自带的窗口打开/关闭过渡。</summary>
    private const int TransitionsForceDisabled = 3;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // 不透明无边框窗口交给 DWM 画圆角。Win10 上没有这个属性，调用失败也无妨（方角可用）。
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            var round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(handle, WindowCornerPreference, ref round, sizeof(int));

            // DWM 自己会给窗口做一段放大/淡入过渡，和面板动画叠加就是"抖一下"。
            var disable = 1;
            DwmSetWindowAttribute(handle, TransitionsForceDisabled, ref disable, sizeof(int));
        }
        catch
        {
            // 老系统没有这个接口。
        }
    }

    /// <summary>在鼠标位置显示面板：先按物理像素摆好位置，再原地淡入。</summary>
    public void ShowAnimated()
    {
        // 唤出前取消空闲回收，否则刚回收完又要重新换页，开面板会有一下顿感。
        MemoryTrim.Cancel();

        // 子窗口打开期间会临时取消置顶，每次唤出都要恢复，否则面板会被别的窗口盖住。
        // 但还有子窗口开着时不能抢回来，否则面板会压住它们。
        if (_openChildCount == 0)
        {
            Topmost = true;
        }

        if (_isHiding)
        {
            // 退场途中又被唤出：把变换和透明度复位到"可见"状态，不要重新走一遍入场。
            _panelShift.BeginAnimation(TranslateTransform.XProperty, null);
            _panelShift.BeginAnimation(TranslateTransform.YProperty, null);
            _panelShift.X = 0;
            _panelShift.Y = 0;
            Panel.BeginAnimation(OpacityProperty, null);
            Panel.Opacity = 1;
            Panel.CacheMode = null;
            _isHiding = false;
            Activate();
            FocusList();
            return;
        }

        if (IsVisible)
        {
            Activate();
            FocusList();
            return;
        }

        // 先按光标所在显示器的高度调整窗口高度，再拿到句柄、摆好位置。
        // 窗口一旦可见就藏不住，先显示再挪动会看到它从默认位置跳到鼠标处——第一次唤出时的抖动就是这么来的。
        AdjustHeight();
        ResetSearch();
        var handle = new WindowInteropHelper(this).EnsureHandle();
        ScreenPlacement.PlaceAtCursor(handle, ScreenMargin);

        // 关键：位移要在 Show 之前就绪，否则会先以原位显示一帧再移，看起来上下抖。
        Panel.RenderTransform = _panelShift;
        _panelShift.BeginAnimation(TranslateTransform.XProperty, null);
        _panelShift.BeginAnimation(TranslateTransform.YProperty, null);
        _panelShift.X = 0;
        _panelShift.Y = EnterOffset;

        // 窗口本身始终不透明，只让内容淡入。窗口级 Opacity 动画会把窗口切成分层窗口，
        // 隐藏后 DWM 残留一帧窗口表面，就是那个黑框。
        Panel.BeginAnimation(OpacityProperty, null);
        Panel.Opacity = 0;

        // 子窗口还开着就继续保持抑制，否则点一下就收起、把子窗口晾在外面。
        _suppressAutoHide = _openChildCount > 0;
        Show();
        RefreshEntries();

        if (PerformanceMode.Enabled)
        {
            // 低性能模式：跳过缩略图预取与入场动画，直接以最终状态出现。
            Panel.BeginAnimation(OpacityProperty, null);
            Panel.Opacity = 1;
            _panelShift.Y = 0;
        }
        else
        {
            PrewarmThumbnails();
            // 先把首次布局算完再启动入场动画：布局连同容器生成如果压在动画开始之后，
            // 动画时钟会在首次绘制前就走完，看起来就是"卡一下直接出现、没有动画"。
            UpdateLayout();
            StartEnterAnimation();
        }

        UpdateTabIndicator(false);
        Activate();
        FocusList();
    }

    /// <summary>
    /// 退场分两种情况：
    /// 1. 面板贴着显示器某条边时，朝那条边滑出屏幕（贴上边就往上退，其他方向同理）；
    /// 2. 面板在屏幕中间时，只向下轻移一小段并快速淡出，距离短、不会出现"嗖一下飞走"的突兀感。
    /// 所有位移都用 RenderTransform，不碰 Window.Left/Top——那两个属性由 Win32 直接摆放，并不可靠。
    /// </summary>
    public void HideAnimated()
    {
        if (!IsVisible || _isHiding)
        {
            return;
        }

        // 未确认的覆盖层随面板一起收掉，避免下次唤出时残留旧的确认框或备注编辑框。
        ResetTransientOverlays();

        if (PerformanceMode.Enabled)
        {
            // 低性能模式：不做退场动画，直接隐藏。
            CalendarPopup.IsOpen = false;
            FinishHide();
            return;
        }

        // 日历弹窗是独立窗口，不跟着主面板一起隐藏，退场前必须先收掉。
        CalendarPopup.IsOpen = false;

        // 退场期间不再推进滚动，避免逐帧回调在窗口开始隐藏后继续改动布局。
        StopScrollAnimation();

        _isHiding = true;
        Panel.RenderTransform = _panelShift;

        var handle = new WindowInteropHelper(this).Handle;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var edge = ScreenPlacement.TryGetExitEdge(handle, dpi, EdgeThreshold, EdgeGap, out var distance);

        // 位移期间用位图缓存，避免每帧重绘阴影和文字导致掉帧。
        Panel.CacheMode = new BitmapCache();

        if (edge == ScreenPlacement.ExitEdge.None)
        {
            // 非贴边：向下 14px + 淡出，150ms 内完成。
            var sink = new DoubleAnimation(0, SinkOffset, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            sink.Smooth();

            // 退场用 120 帧而不是满刷新率：窗口整体 Opacity 走分层窗口，
            // 频率太高会和 DWM 合成错位、隐藏后残留旧表面（黑框）。
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150));
            fade.Smooth(AnimationHelper.ExitFrameRate);

            var finished = 0;
            void OnDone()
            {
                // 两个动画各自 Complete 一次，只处理第一次。
                if (Interlocked.Exchange(ref finished, 1) == 1)
                {
                    return;
                }

                FinishHide();
            }

            sink.Completed += (_, _) => OnDone();
            fade.Completed += (_, _) => OnDone();

            _panelShift.BeginAnimation(TranslateTransform.YProperty, sink);
            Panel.BeginAnimation(OpacityProperty, fade);
            return;
        }

        // 贴边：朝对应方向移出工作区。距离已经算到屏幕外。
        // 同时叠加整体淡出——改成不透明窗口后，窗口底色不会跟着 Panel 的位移走，
        // 只移动内容会在原地留下一个空的深色矩形。
        var target = edge is ScreenPlacement.ExitEdge.Top or ScreenPlacement.ExitEdge.Left
            ? -distance
            : distance;

        var property = edge is ScreenPlacement.ExitEdge.Left or ScreenPlacement.ExitEdge.Right
            ? TranslateTransform.XProperty
            : TranslateTransform.YProperty;

        var slide = new DoubleAnimation(0, target, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        slide.Smooth();

        // 同上：位移可以高帧率，整体淡出保持 120 帧，避免隐藏后残留窗口表面。
        var edgeFade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150));
        edgeFade.Smooth(AnimationHelper.ExitFrameRate);

        var edgeFinished = 0;
        void OnEdgeDone()
        {
            if (Interlocked.Exchange(ref edgeFinished, 1) == 1)
            {
                return;
            }

            FinishHide();
        }

        slide.Completed += (_, _) => OnEdgeDone();
        edgeFade.Completed += (_, _) => OnEdgeDone();

        _panelShift.BeginAnimation(property, slide);
        Panel.BeginAnimation(OpacityProperty, edgeFade);
    }

    private void FinishHide()
    {
        StopScrollAnimation();

        // 先隐藏，再清理状态。窗口还在屏幕上时改这些属性，DWM 会把旧表面重新画出来。
        Hide();

        _panelShift.BeginAnimation(TranslateTransform.XProperty, null);
        _panelShift.BeginAnimation(TranslateTransform.YProperty, null);
        _panelShift.X = 0;
        _panelShift.Y = 0;

        // 窗口本身从来不改透明度，这里只把内容层复位，供下次显示使用。
        Panel.BeginAnimation(OpacityProperty, null);
        Panel.Opacity = 1;

        Panel.CacheMode = null;
        _isHiding = false;

        // 面板收起、且没有子窗口时，过一会儿把闲置的工作集还给系统。
        // 复制大图会瞬时占几十 MB（位图 + 编码缓冲），不给回去的话任务管理器里会一直虚高。
        MemoryTrim.ScheduleLater(() => !IsVisible && _openChildCount == 0);
    }

    public void RequestClear()
    {
        if (!IsVisible)
        {
            ShowAnimated();
        }

        // 同一个确认层，按当前视图切换语义与文案。
        SetConfirmText();
        ConfirmOverlay.Visibility = Visibility.Visible;
    }

    private void AdjustHeight()
    {
        // 多屏高度 / DPI 可能不同：用光标所在显示器的工作区换算成 DIP。
        var workHeightDip = ScreenPlacement.GetCursorWorkAreaHeightDip();
        Height = workHeightDip <= 0
            ? DefaultHeight
            : Math.Min(DefaultHeight, Math.Max(320, workHeightDip - 24));
    }

    private void StartEnterAnimation()
    {
        // 只让内容淡入，窗口本身保持不透明，不进入分层窗口模式。
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160));
        fade.Smooth();
        fade.Completed += (_, _) =>
        {
            Panel.BeginAnimation(OpacityProperty, null);
            Panel.Opacity = 1;
        };

        var rise = new DoubleAnimation(EnterOffset, 0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        rise.Smooth();
        rise.Completed += (_, _) =>
        {
            _panelShift.BeginAnimation(TranslateTransform.YProperty, null);
            _panelShift.Y = 0;
        };

        Panel.BeginAnimation(OpacityProperty, fade);
        _panelShift.BeginAnimation(TranslateTransform.YProperty, rise);
    }

    private void RefreshEntries()
    {
        // 不再逐个清空条目的预览路径缓存：每次唤出都清一遍意味着上千次属性通知，
        // 展开的卡片还要重新 File.Exists 一次。缩略图生成后 SetPreview 会自己失效并通知。
        if (_listStale)
        {
            // 每次唤出都从最新的条目开始看，不留着上次收起时的滚动位置。
            RebuildList(resetScroll: true);
        }
        else
        {
            // 数据没变时容器不用重建，只回到顶部并重算可见卡片的相对时间。
            StopScrollAnimation();
            FindListScrollViewer()?.ScrollToVerticalOffset(0);
            RefreshRelativeTimes();
        }

        RefreshFileStatesInBackground();
    }

    /// <summary>
    /// 列表不重建时刷新可见卡片上的相对时间，否则收起几分钟再唤出仍显示上次的"3 分钟前"。
    /// 只有展开着的条目在视觉树里，折叠日期的卡片没有监听者，不必遍历全部历史。
    /// </summary>
    private void RefreshRelativeTimes()
    {
        foreach (var item in _listItems)
        {
            if (item is ClipboardEntry entry)
            {
                entry.RefreshRelativeTime();
            }
        }
    }

    /// <summary>
    /// 后台预热缩略图：面板打开时在后台解好当前列表最前面的几张，
    /// 切换分类和滚动时界面线程就不用现解码，不会卡顿。
    /// </summary>
    private void PrewarmThumbnails()
    {
        // 只预热一屏多一点。全量预热会把上千张缩略图一次性解进缓存：
        // 内存直接顶到上限，CPU 也白白解码一堆根本看不到的图。
        // 滚动时转换器会按需解码并进缓存，不会卡。
        var paths = new List<string>();
        foreach (var item in _listItems)
        {
            if (item is not ClipboardEntry entry || entry.IsDeleted)
            {
                continue;
            }

            var name = entry.Blob ?? entry.Preview;
            if (name is not null)
            {
                paths.Add(Path.Combine(AppPaths.ThumbsDir, name));
            }

            if (paths.Count >= PrewarmCount)
            {
                break;
            }
        }

        QueuePrewarm(paths);
    }

    /// <summary>把一批缩略图交给后台预热；同一时间只跑一批，避免快速滚动时任务叠加。</summary>
    private void QueuePrewarm(List<string> paths)
    {
        if (paths.Count == 0 || Interlocked.CompareExchange(ref _prewarmRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                ThumbnailConverter.Prewarm(paths);
            }
            finally
            {
                Volatile.Write(ref _prewarmRunning, 0);
            }
        });
    }

    /// <summary>
    /// 源文件是否还在、是不是文件夹，都需要磁盘探测，放到后台做：
    /// 指向移动硬盘或离线网络位置的记录不会再让面板打开时卡住。
    /// </summary>
    private void RefreshFileStatesInBackground()
    {
        if (_fileStateRunning)
        {
            return;
        }

        // 每次唤出都全量扫盘太浪费：短时间内的重复唤出直接跳过。
        // 文件状态不需要秒级新鲜，用户删完文件再打开面板看到标红就够了。
        var now = DateTime.UtcNow;
        if ((now - _lastFileScan).TotalSeconds < 5)
        {
            return;
        }

        // 只检查当前列表里真正展开的条目：折叠日期的文件状态等展开后再刷，
        // 没必要每次唤出都把上千个路径 File.Exists 一遍（网络盘/移动硬盘上尤其慢）。
        var targets = _listItems
            .OfType<ClipboardEntry>()
            .Where(entry => entry.HasFiles && !entry.IsDeleted)
            .ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        _fileStateRunning = true;
        _lastFileScan = now;
        _ = Task.Run(() =>
        {
            var results = new (ClipboardEntry Entry, int Missing, int Total, int Directories)[targets.Length];
            var completed = 0;
            try
            {
                for (var index = 0; index < targets.Length; index++)
                {
                    var (missing, total, directories) = targets[index].InspectFiles();
                    results[index] = (targets[index], missing, total, directories);
                    completed = index + 1;
                }
            }
            catch (Exception ex)
            {
                Log.Error("检查源文件状态失败", ex);
            }

            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _fileStateRunning = false;
                    if (!IsVisible)
                    {
                        return;
                    }

                    // 只回填已经算完的项：中途异常时数组尾部的默认值 entry 为 null。
                    for (var index = 0; index < completed; index++)
                    {
                        var (entry, missing, total, directories) = results[index];
                        entry.ApplyFileState(missing, total, directories);
                    }
                }));
            }
            catch (Exception ex)
            {
                _fileStateRunning = false;
                Log.Error("回填源文件状态失败", ex);
            }
        });
    }

    /// <summary>当前开着几个子窗口。全部关掉后才恢复面板的置顶和自动收起。</summary>
    private int _openChildCount;

    /// <summary>
    /// 打开子窗口时保留主面板。子窗口摆在面板右侧，不遮挡，留着面板能看清是从哪一项展开的。
    /// 面板是置顶窗口，必须让出置顶，否则会压住子窗口和其他程序。
    /// </summary>
    private void KeepOpenForChild()
    {
        StopScrollAnimation();
        _openChildCount++;
        _suppressAutoHide = true;
        ScreenPlacement.MakeNonTopmost(new WindowInteropHelper(this).Handle);
    }

    /// <summary>一个子窗口关闭了。还有别的开着就继续让位。</summary>
    private void ReleaseChildSlot()
    {
        _openChildCount = Math.Max(0, _openChildCount - 1);
        if (_openChildCount > 0)
        {
            return;
        }

        _suppressAutoHide = false;
        if (IsVisible)
        {
            ScreenPlacement.MakeTopmost(new WindowInteropHelper(this).Handle);
        }
    }

    /// <summary>同一个条目的查看器只保留一个，重复右键时激活已经打开的那个。</summary>
    private bool TryActivateChild(string key)
    {
        if (_childWindows.TryGetValue(key, out var existing) && existing.IsVisible)
        {
            existing.Activate();
            return true;
        }

        return false;
    }

    private void RegisterChild(string key, Window window)
    {
        _childWindows[key] = window;
        window.Closed += (_, _) =>
        {
            if (_childWindows.TryGetValue(key, out var tracked) && ReferenceEquals(tracked, window))
            {
                _childWindows.Remove(key);
            }

            ReleaseChildSlot();
        };
    }

    private void FocusList()
    {
        if (EntryList.SelectedItem is not ClipboardEntry)
        {
            FocusFirstEntry();
        }

        EntryList.Focus();
    }

    /// <summary>选中列表里的第一条记录。日期标题不参与选中。</summary>
    private void FocusFirstEntry()
    {
        if (_entryPositions.Count > 0)
        {
            EntryList.SelectedItems.Clear();
            EntryList.SelectedIndex = _entryPositions[0];
        }
    }


    private void UpdateStatus()
    {
        if (!_ready)
        {
            return;
        }

        // 重排时已经数过了，直接取；再跑一遍过滤等于把搜索全文扫描做两次。
        var shown = _shownCount;
        var blobBytes = 0L;
        var activeCount = 0;
        foreach (var entry in _store.Entries)
        {
            if (!entry.IsDeleted)
            {
                activeCount++;
            }

            if (entry.Kind == EntryKind.Image && entry.Blob is not null)
            {
                blobBytes += entry.Bytes;
            }
        }

        // 全部页签没在搜索时，列表里只实化了展开的日期，状态栏给总数更有参考意义。
        var searching = !string.IsNullOrWhiteSpace(_searchText);
        CountText.Text = _kindFilter switch
        {
            "trash" => L10n.F("count.trash", shown),
            "all" when !searching => L10n.NF(activeCount, "count.all.one", "count.all", activeCount),
            "all" => L10n.NF(shown, "count.all.one", "count.all", shown),
            _ => L10n.F("count.filtered", shown, activeCount)
        };

        // 空提示看的是"列表里有没有东西"，不是"展开的条目数"：
        // 凌晨刚过时今天没有记录、旧日期全部折叠，此时列表里有日期标题，不该提示"没有匹配的记录"。
        EmptyHint.Text = _kindFilter == "trash"
            ? L10n.T("empty.trash")
            : activeCount == 0
                ? L10n.T("empty.history")
                : L10n.T("empty.noMatch");
        EmptyHint.Visibility = _listItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!_toastTimer.IsEnabled)
        {
            StatusText.Text = L10n.F("status.blobCache", ClipboardEntry.FormatBytes(blobBytes));
        }
    }

    private void ShowToast(string message, bool isError = false, bool allowUndo = false)
    {
        StatusText.Text = message;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "DangerBrush" : "TextSecondaryBrush");
        UndoButton.Visibility = allowUndo ? Visibility.Visible : Visibility.Collapsed;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private async void CopyEntry(ClipboardEntry entry)
    {
        if (_writeBackPending)
        {
            return;
        }

        _writeBackPending = true;
        try
        {
            var (ok, message) = await ClipboardWriter.PutAsync(entry);
            if (!ok)
            {
                ShowToast(message, true);
                return;
            }

            Log.Info($"已写回剪切板：{entry.LogTag}");
            HideAnimated();
        }
        finally
        {
            _writeBackPending = false;
        }
    }

    /// <summary>
    /// 单击/回车：写入剪切板后隐藏面板，把焦点还给原窗口并自动粘贴一次。
    /// 目标窗口不可用时退化为"只复制"，不会把按键发到别处。
    /// </summary>
    private async void PasteEntry(ClipboardEntry entry)
    {
        if (_writeBackPending)
        {
            return;
        }

        _writeBackPending = true;
        try
        {
            var (ok, message) = await ClipboardWriter.PutAsync(entry);
            if (!ok)
            {
                ShowToast(message, true);
                return;
            }

            Log.Info($"已写回剪切板：{entry.LogTag}");

            var target = _targetWindow;
            var logTag = entry.LogTag;
            if (!InputSender.IsUsableTarget(target))
            {
                // 没有可粘贴的目标（例如从托盘点开），保持原来的滑出退场。
                HideAnimated();
                return;
            }

            // 立即隐藏，让系统尽快把焦点交还给目标窗口；此时不做退场动画以免拖慢粘贴。
            SuppressAndHide();
            // 日志只记脱敏标识，绝不把正文标题交给后台日志。
            _ = Task.Run(() => InputSender.PasteInto(target, logTag));
        }
        finally
        {
            _writeBackPending = false;
        }
    }

    private void SuppressAndHide()
    {
        ResetTransientOverlays();
        StopScrollAnimation();
        _isHiding = false;
        BeginAnimation(LeftProperty, null);
        Panel.BeginAnimation(OpacityProperty, null);
        Panel.Opacity = 1;
        Hide();
    }

    /// <summary>收起主面板时清掉确认层与备注编辑层，防止下次唤出时保留上一次的临时状态。</summary>
    private void ResetTransientOverlays()
    {
        ConfirmOverlay.Visibility = Visibility.Collapsed;
        HideNoteEditor();
    }

    /// <summary>由 App 在每次打开面板前告知：粘贴要把焦点还给哪个窗口。</summary>
    public void SetTargetWindow(IntPtr hwnd) => _targetWindow = hwnd;

    private void CopyPlainText(ClipboardEntry entry)
    {
        if (!ClipboardWriter.PutPlainText(entry, out var message))
        {
            ShowToast(message, true);
            return;
        }

        Log.Info($"已写回纯文本：{entry.LogTag}");
        HideAnimated();
    }

    private void DeleteEntry(ClipboardEntry entry) => DeleteEntries(new[] { entry });

    private void DeleteEntries(IReadOnlyList<ClipboardEntry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        var moved = entries.Count == 1
            ? RemoveSingleEntry(entries[0])
            : _store.RemoveMany(entries);

        if (moved <= 0)
        {
            return;
        }

        var message = moved == 1 ? L10n.T("toast.deleted") : L10n.F("toast.deletedCount", moved);
        ShowToast(message, allowUndo: true);
    }

    private int RemoveSingleEntry(ClipboardEntry entry)
    {
        if (entry.IsDeleted)
        {
            return 0;
        }

        _store.Remove(entry);
        return 1;
    }

    private void DeleteSelectedEntries()
    {
        if (IsTrashView)
        {
            return;
        }

        var selected = SelectedEntries();
        if (selected.Count > 0)
        {
            DeleteEntries(selected);
        }
    }

    /// <summary>当前选中的条目（跳过日期标题）。</summary>
    private List<ClipboardEntry> SelectedEntries()
    {
        var list = new List<ClipboardEntry>();
        foreach (var item in EntryList.SelectedItems)
        {
            if (item is ClipboardEntry entry)
            {
                list.Add(entry);
            }
        }

        return list;
    }

    /// <summary>Ctrl+A：选中当前列表里所有条目（日期标题不参与）。</summary>
    private void SelectAllEntries()
    {
        if (_entryPositions.Count == 0)
        {
            return;
        }

        EntryList.SelectedItems.Clear();
        foreach (var position in _entryPositions)
        {
            EntryList.SelectedItems.Add(_listItems[position]);
        }
    }

    private void UndoDelete()
    {
        ShowToast(_store.UndoLastDelete() ? L10n.T("toast.undone") : L10n.T("toast.nothingUndo"));
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        UndoButton.Visibility = Visibility.Collapsed;
        UndoDelete();
    }

    private void TogglePin(ClipboardEntry entry)
    {
        _store.TogglePin(entry);
        EntryList.SelectedItem = entry;
        EntryList.ScrollIntoView(entry);
    }

    private void SaveImage(ClipboardEntry entry)
    {
        if (entry.BlobFullPath is not { } blob)
        {
            return;
        }

        // 打开对话框期间不要因为失焦而自动收起面板。
        _suppressAutoHide = true;
        try
        {
            var name = $"OatClipboard-{entry.CreatedUtc.ToLocalTime():yyyyMMdd-HHmmss}.png";
            if (SafeFile.SavePngWithDialog(this, blob, name))
            {
                ShowToast(L10n.T("toast.saved"));
            }
        }
        finally
        {
            // 子窗口还开着就继续保持抑制，别把面板一起放回去。
            _suppressAutoHide = _openChildCount > 0;
        }
    }

    /// <summary>
    /// 把文件类条目里仍然存在的文件复制到用户亲自选定的文件夹。
    /// 只复制、不移动，同名文件绝不覆盖。
    /// </summary>
    private async void SaveFiles(ClipboardEntry entry)
    {
        var all = entry.Files ?? new List<string>();
        // 文件夹也支持另存（递归复制），与展开文件窗保持一致。
        var sources = all.Where(path => File.Exists(path) || Directory.Exists(path)).ToList();
        if (sources.Count == 0)
        {
            ShowToast(L10n.T("toast.noFilesToSave"), true);
            return;
        }

        _suppressAutoHide = true;
        try
        {
            // 选目录必须在界面线程；真正的复制放到后台，大文件也不会卡住面板。
            if (!SafeFile.TryPickFolder(this, out var folder))
            {
                return;
            }

            ShowToast(L10n.NF(sources.Count, "toast.saving.one", "toast.saving", sources.Count));
            var (copied, failed) = await Task.Run(() => SafeFile.CopyFiles(folder, sources));

            var message = L10n.F("toast.savedCount", copied);
            if (failed > 0)
            {
                message += L10n.F("toast.failedCount", failed);
            }

            var skipped = all.Count - sources.Count;
            if (skipped > 0)
            {
                message += L10n.F("toast.skippedCount", skipped);
            }

            ShowToast(message, failed > 0);
        }
        catch (Exception ex)
        {
            Log.Error("另存文件失败", ex);
            ShowToast(L10n.T("toast.saveFailed") + ex.Message, true);
        }
        finally
        {
            // 子窗口还开着就继续保持抑制，别把面板一起放回去。
            _suppressAutoHide = _openChildCount > 0;
        }
    }

    private void RevealFiles(ClipboardEntry entry)
    {
        var existing = entry.Files?.FirstOrDefault(path => File.Exists(path) || Directory.Exists(path));
        if (existing is null)
        {
            ShowToast(L10n.T("toast.sourceMissing"), true);
            return;
        }

        SafeFile.RevealInExplorer(existing);
    }

    private void ShowEntryMenu(ClipboardEntry entry, FrameworkElement target, PlacementMode placement)
    {
        // 右键点在多选选中的卡片上：给出批量菜单；否则按单击条目处理。
        var selected = SelectedEntries();
        if (selected.Count > 1 && selected.Contains(entry))
        {
            ShowBatchMenu(selected, target, placement);
            return;
        }

        if (IsTrashView)
        {
            ShowTrashMenu(entry, target, placement);
            return;
        }

        var menu = new ContextMenu
        {
            Style = (Style)FindResource("ContextMenuStyle"),
            PlacementTarget = target,
            Placement = placement,
            DataContext = entry
        };

        menu.Items.Add(CreateMenuItem(L10n.T("menu.copy"), () => CopyEntry(entry)));

        if (entry.Kind == EntryKind.RichText)
        {
            menu.Items.Add(CreateMenuItem(L10n.T("menu.copyPlain"), () => CopyPlainText(entry)));
        }

        if (entry.Kind is EntryKind.Text or EntryKind.RichText)
        {
            menu.Items.Add(CreateMenuItem(L10n.T("menu.expand"), () => ShowTextWindow(entry)));
        }

        menu.Items.Add(CreateMenuItem(L10n.T("menu.note"), () => ShowNoteEditor(entry)));
        if (!string.IsNullOrWhiteSpace(entry.Note))
        {
            menu.Items.Add(CreateMenuItem(L10n.T("menu.clearNote"), () => _store.SetNote(entry, null)));
        }

        if (entry.HasFiles)
        {
            // 单张图片可以直接预览；多张走"展开文件"，在缩略图里逐张预览。
            if (entry.Kind == EntryKind.Images && entry.Files is { Count: 1 } only &&
                FilePreview.CanPreview(only[0]) && File.Exists(only[0]))
            {
                menu.Items.Add(CreateMenuItem(L10n.T("menu.previewImage"),
                    () => ShowImagePreview(only[0], Path.GetFileName(only[0]), this)));
            }

            // 图片文件和普通文件共用同一套路径操作，区别只在文案。
            var label = entry.ItemCount > 1 ? L10n.T("menu.openFirst") : L10n.T("menu.open");
            menu.Items.Add(CreateMenuItem(label, () => OpenEntry(entry)));
            menu.Items.Add(CreateMenuItem(L10n.T("menu.gallery"), () => ShowGallery(entry)));
        }
        else if (entry.Kind == EntryKind.Image)
        {
            if (entry.BlobFullPath is { } blob && File.Exists(blob))
            {
                menu.Items.Add(CreateMenuItem(L10n.T("menu.previewImage"),
                    () => ShowImagePreview(blob, entry.Title, this, () => entry.Title)));
            }

            menu.Items.Add(CreateMenuItem(L10n.T("menu.open"), () => OpenEntry(entry)));
        }

        menu.Items.Add(CreateMenuItem(entry.IsPinned ? L10n.T("menu.unpin") : L10n.T("menu.pin"), () => TogglePin(entry)));

        if (entry.Kind == EntryKind.Image && entry.Blob is not null)
        {
            menu.Items.Add(CreateMenuItem(L10n.T("menu.saveAs"), () => SaveImage(entry)));
        }

        if (entry.HasFiles)
        {
            menu.Items.Add(CreateMenuItem(L10n.T("menu.saveAs"), () => SaveFiles(entry)));
            menu.Items.Add(CreateMenuItem(L10n.T("menu.reveal"), () => RevealFiles(entry)));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem(L10n.T("menu.trash"), () => DeleteEntry(entry)));
        menu.IsOpen = true;
    }

    /// <summary>用系统默认关联程序打开图片缓存或文件；不做任何复制或移动。</summary>
    private void OpenEntry(ClipboardEntry entry)
    {
        var path = entry.HasFiles
            ? entry.Files!.FirstOrDefault(item => File.Exists(item) || Directory.Exists(item))
            : entry.BlobFullPath;

        if (string.IsNullOrEmpty(path) || (!File.Exists(path) && !Directory.Exists(path)))
        {
            ShowToast(L10n.T("toast.fileGone"), true);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Log.Info("已用系统默认方式打开");
        }
        catch (Exception ex)
        {
            Log.Error("打开文件失败", ex);
            ShowToast(L10n.T("toast.openFailed") + ex.Message, true);
        }
    }

    /// <summary>弹出可拉伸的文本查看器，显示完整内容。</summary>
    private void ShowTextWindow(ClipboardEntry entry)
    {
        if (string.IsNullOrEmpty(entry.Text))
        {
            return;
        }

        var key = "text:" + entry.Id;
        if (TryActivateChild(key))
        {
            return;
        }

        var window = new TextWindow(entry.Title, entry.Text)
        {
            WindowStartupLocation = WindowStartupLocation.Manual
        };

        RegisterChild(key, window);

        // 先拿到句柄摆到主窗口右侧再显示，避免窗口先出现在别处再跳过来。
        var handle = new WindowInteropHelper(window).EnsureHandle();
        ScreenPlacement.PlaceRightOf(handle, new WindowInteropHelper(this).Handle, 6);
        ScreenPlacement.MakeNonTopmost(handle);

        KeepOpenForChild();
        window.Show();

        // Show 之后 WPF 会重新调整一次 Z 序，这里再取消一次置顶，确保它只是普通窗口。
        ScreenPlacement.MakeNonTopmost(handle);
        window.Activate();
    }

    /// <summary>弹出缩略图预览窗口：默认只加载前一批，点省略号继续往下加载。</summary>
    private void ShowGallery(ClipboardEntry entry)
    {
        if (!entry.HasFiles)
        {
            return;
        }

        var key = "gallery:" + entry.Id;
        if (TryActivateChild(key))
        {
            return;
        }

        var window = new GalleryWindow(entry, _store.Settings.PreviewBatchSize, _store, _targetWindow, ShowImagePreview)
        {
            WindowStartupLocation = WindowStartupLocation.Manual
        };

        RegisterChild(key, window);

        var handle = new WindowInteropHelper(window).EnsureHandle();
        ScreenPlacement.PlaceRightOf(handle, new WindowInteropHelper(this).Handle, 6);

        KeepOpenForChild();
        window.Show();
        ScreenPlacement.MakeNonTopmost(handle);
        window.Activate();
    }

    /// <summary>
    /// 弹出图片预览窗。owner 是发起预览的窗口：主面板或缩略图窗口。
    /// 预览窗设成它的 Owner，自然压在它上面并随它一起关闭。
    /// 同一个文件只保留一个预览窗，重复请求时激活已经打开的那个。
    /// </summary>
    private Window? ShowImagePreview(string path, string title, Window owner) =>
        OpenImagePreview(path, title, owner, null);

    private Window? ShowImagePreview(string path, string title, Window owner, Func<string>? titleProvider) =>
        OpenImagePreview(path, title, owner, titleProvider);

    private Window? OpenImagePreview(string path, string title, Window owner, Func<string>? titleProvider)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            ShowToast(L10n.T("toast.fileGone"), true);
            return null;
        }

        var key = "image:" + path.ToLowerInvariant();
        if (TryActivateChild(key))
        {
            return null;
        }

        var window = new ImageWindow(path, title, owner, titleProvider)
        {
            WindowStartupLocation = WindowStartupLocation.Manual
        };

        RegisterChild(key, window);

        var handle = new WindowInteropHelper(window).EnsureHandle();
        var anchor = new WindowInteropHelper(owner).Handle;
        ScreenPlacement.PlaceRightOf(handle, anchor, 6);

        KeepOpenForChild();
        window.Show();
        ScreenPlacement.MakeNonTopmost(handle);
        window.Activate();
        return window;
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current is not App app)
        {
            return;
        }

        // 设置窗摆在面板右侧，两者并排不遮挡，所以面板保持显示。
        var handle = new WindowInteropHelper(this).Handle;

        if (app.HasSettingsWindow)
        {
            // 已经开着，只把它拉到前面。面板可能刚被热键重新唤出成置顶状态，这里再让一次位。
            _suppressAutoHide = true;
            ScreenPlacement.MakeNonTopmost(handle);
            app.ShowSettings();
            return;
        }

        KeepOpenForChild();
        app.ShowSettings(ReleaseChildSlot, handle);
    }

    /// <summary>回收站里的卡片只提供"恢复 / 彻底删除"两个动作。</summary>
    private void ShowTrashMenu(ClipboardEntry entry, FrameworkElement target, PlacementMode placement)
    {
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("ContextMenuStyle"),
            PlacementTarget = target,
            Placement = placement,
            DataContext = entry
        };

        menu.Items.Add(CreateMenuItem(L10n.T("menu.restore"), () => RestoreEntry(entry)));
        menu.Items.Add(CreateMenuItem(L10n.T("menu.purge"), () => PurgeEntry(entry)));
        menu.IsOpen = true;
    }

    private void RestoreEntry(ClipboardEntry entry)
    {
        _store.Restore(entry);
        ShowToast(L10n.T("toast.restored"));
    }

    private void PurgeEntry(ClipboardEntry entry)
    {
        _store.Purge(entry);
        ShowToast(L10n.T("toast.purged"));
    }

    /// <summary>多选后的批量操作菜单：普通视图可批量置顶 / 移入回收站，回收站可批量恢复 / 彻底删除。</summary>
    private void ShowBatchMenu(List<ClipboardEntry> entries, FrameworkElement target, PlacementMode placement)
    {
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("ContextMenuStyle"),
            PlacementTarget = target,
            Placement = placement
        };

        if (IsTrashView)
        {
            menu.Items.Add(CreateMenuItem(L10n.F("menu.restoreMany", entries.Count),
                () => RestoreEntries(entries)));
            menu.Items.Add(CreateMenuItem(L10n.F("menu.purgeMany", entries.Count),
                () => PurgeEntries(entries)));
        }
        else
        {
            var unpinned = entries.Where(item => !item.IsPinned).ToList();
            var pinned = entries.Where(item => item.IsPinned).ToList();
            if (unpinned.Count > 0)
            {
                menu.Items.Add(CreateMenuItem(L10n.F("menu.pinMany", unpinned.Count),
                    () => PinEntries(unpinned, true)));
            }

            if (pinned.Count > 0)
            {
                menu.Items.Add(CreateMenuItem(L10n.F("menu.unpinMany", pinned.Count),
                    () => PinEntries(pinned, false)));
            }

            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
            }

            menu.Items.Add(CreateMenuItem(L10n.F("menu.trashMany", entries.Count),
                () => DeleteEntries(entries)));
        }

        menu.IsOpen = true;
    }

    private void PinEntries(IReadOnlyCollection<ClipboardEntry> entries, bool pinned) =>
        _store.SetPinned(entries, pinned);

    private void RestoreEntries(IReadOnlyCollection<ClipboardEntry> entries)
    {
        var restored = _store.RestoreMany(entries);
        if (restored > 0)
        {
            ShowToast(L10n.F("toast.restoredCount", restored));
        }
    }

    private void PurgeEntries(IReadOnlyCollection<ClipboardEntry> entries)
    {
        var purged = _store.PurgeMany(entries);
        if (purged > 0)
        {
            ShowToast(L10n.F("toast.purgedCount", purged));
        }
    }

    // ---------- 备注 ----------

    private void ShowNoteEditor(ClipboardEntry entry)
    {
        _noteTarget = entry;
        NoteInput.Text = entry.Note ?? string.Empty;
        NoteOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            NoteInput.Focus();
            NoteInput.SelectAll();
        }));
    }

    private void HideNoteEditor()
    {
        NoteOverlay.Visibility = Visibility.Collapsed;
        _noteTarget = null;
    }

    private void CommitNote()
    {
        var target = _noteTarget;
        if (target is not null)
        {
            _store.SetNote(target, NoteInput.Text);
        }

        HideNoteEditor();
    }

    private void NoteOk_Click(object sender, RoutedEventArgs e) => CommitNote();

    private void NoteCancel_Click(object sender, RoutedEventArgs e) => HideNoteEditor();

    private MenuItem CreateMenuItem(string header, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            Style = (Style)FindResource("MenuItemStyle")
        };

        item.Click += (_, _) => action();
        return item;
    }

    private void MoveSelection(int delta)
    {
        if (_entryPositions.Count == 0)
        {
            return;
        }

        // 上下键只在条目之间跳，日期标题不占位置。
        var current = EntryList.SelectedItem is ClipboardEntry selected
            ? _entryPositions.IndexOf(_listItems.IndexOf(selected))
            : -1;

        var index = current < 0
            ? (delta > 0 ? 0 : _entryPositions.Count - 1)
            : Math.Clamp(current + delta, 0, _entryPositions.Count - 1);

        var position = _entryPositions[index];
        EntryList.SelectedItems.Clear();
        EntryList.SelectedIndex = position;
        EntryList.ScrollIntoView(_listItems[position]);
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (!_suppressAutoHide)
        {
            HideAnimated();
        }
    }

    /// <summary>
    /// 日历弹窗的外部点击由 Popup 自己的 StaysOpen=False 负责；这里只做兜底，
    /// 并且必须先排除"点击落在月历内部"的情况——否则会把格子的点击截断，
    /// 用户会看到弹窗闪一下、列表没跳转，还可能把点击漏给下面的卡片。
    /// </summary>
    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!CalendarPopup.IsOpen || CalendarButton.IsMouseOver)
        {
            return;
        }

        if (IsInsideCalendarPopup(e.Source as DependencyObject))
        {
            return;
        }

        CalendarPopup.IsOpen = false;
    }

    /// <summary>判断点击源是否在月历弹窗内部。Popup 的内容不在主窗口视觉树里，要按 Popup 的 Child 判断。</summary>
    private bool IsInsideCalendarPopup(DependencyObject? source)
    {
        var child = CalendarPopup.Child;
        if (child is null || source is null)
        {
            return false;
        }

        while (source is not null)
        {
            if (ReferenceEquals(source, child))
            {
                return true;
            }

            if (source is FrameworkContentElement content)
            {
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

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var inSearch = SearchBox.IsKeyboardFocusWithin;
        var control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        if (e.Key == Key.Escape)
        {
            if (CalendarPopup.IsOpen)
            {
                // 日历弹窗是独立窗口，Esc 的第一层应该收它。
                CalendarPopup.IsOpen = false;
            }
            else if (ConfirmOverlay.Visibility == Visibility.Visible)
            {
                ConfirmOverlay.Visibility = Visibility.Collapsed;
            }
            else if (NoteOverlay.Visibility == Visibility.Visible)
            {
                HideNoteEditor();
            }
            else if (_searchExpanded)
            {
                // 搜索展开时，Esc 先收起搜索，再按一次才关闭面板。
                CollapseSearch();
            }
            else
            {
                HideAnimated();
            }

            e.Handled = true;
            return;
        }

        // 备注编辑层打开时只响应 Enter 确认 / Esc 取消，避免误触底层列表操作。
        if (NoteOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Enter)
            {
                CommitNote();
                e.Handled = true;
            }

            return;
        }

        if (ConfirmOverlay.Visibility == Visibility.Visible)
        {
            return;
        }

        if (e.Key == Key.F && control)
        {
            ExpandSearch();
            e.Handled = true;
            return;
        }

        // 搜索框里的 Enter / Up / Down / Ctrl+Z / Delete / 数字键全部交给 TextBox 自己处理：
        // 否则输入查询时按 Enter 会直接把旧结果粘贴出去，Ctrl+Z 会误撤销删除。
        if (inSearch)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                if (EntryList.SelectedItem is ClipboardEntry selected)
                {
                    ActivateEntry(selected);
                }

                e.Handled = true;
                return;

            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                return;

            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                return;

            case Key.Z when control:
                UndoDelete();
                e.Handled = true;
                return;

            case Key.A when control:
                SelectAllEntries();
                e.Handled = true;
                return;

            case Key.Delete:
                DeleteSelectedEntries();
                e.Handled = true;
                return;

            case >= Key.D1 and <= Key.D9:
                CopyByIndex(e.Key - Key.D1);
                e.Handled = true;
                return;

            case >= Key.NumPad1 and <= Key.NumPad9:
                CopyByIndex(e.Key - Key.NumPad1);
                e.Handled = true;
                return;
        }
    }

    private void CopyByIndex(int index)
    {
        // 数字键对应的是"第几条记录"，日期标题不占编号。
        if (index >= 0 && index < _entryPositions.Count)
        {
            ActivateEntry((ClipboardEntry)_listItems[_entryPositions[index]]);
        }
    }

    /// <summary>主列表是粘贴，回收站里则是恢复。</summary>
    private void ActivateEntry(ClipboardEntry entry)
    {
        if (IsTrashView)
        {
            RestoreEntry(entry);
            return;
        }

        PasteEntry(entry);
    }

    /// <summary>拖动超过这个距离才算拖放，否则仍然按单击处理。</summary>
    private const double DragThreshold = 4;

    private Point _cardDragOrigin;
    private bool _cardDragArmed;

    /// <summary>拖放刚结束时系统会补发一次鼠标抬起，这段时间内不要再触发粘贴。</summary>
    private DateTime _suppressClickUntil;

    private void Card_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 在卡片按钮上按下、或按着 Ctrl/Shift 多选时，不启动整卡拖拽。
        if (e.ChangedButton != MouseButton.Left ||
            IsInsideButton(e.OriginalSource as DependencyObject) ||
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
        {
            _cardDragArmed = false;
            return;
        }

        _cardDragOrigin = e.GetPosition(this);
        _cardDragArmed = true;
    }

    private void Card_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_cardDragArmed || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var offset = e.GetPosition(this) - _cardDragOrigin;
        if (Math.Abs(offset.X) < DragThreshold && Math.Abs(offset.Y) < DragThreshold)
        {
            return;
        }

        _cardDragArmed = false;
        if (sender is FrameworkElement { DataContext: ClipboardEntry entry })
        {
            BeginDrag(entry);
        }
    }

    /// <summary>
    /// 把条目拖到别的程序，效果等同于资源管理器里拖文件：
    /// 目标是资源管理器就复制文件，是聊天软件就加附件，是文本框就插入文本。
    /// </summary>
    private void BeginDrag(ClipboardEntry entry)
    {
        var data = ClipboardWriter.CreateDragData(entry);
        if (data is null)
        {
            ShowToast(L10n.T("drag.empty"), true);
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;

        // 拖放期间鼠标在别的窗口上，面板失焦不能被当成"点外面"收起来。
        _suppressAutoHide = true;
        ScreenPlacement.MakeNonTopmost(handle);

        try
        {
            DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);
        }
        catch (Exception ex)
        {
            Log.Error("拖放失败", ex);
        }
        finally
        {
            _suppressClickUntil = DateTime.UtcNow.AddMilliseconds(300);
            _suppressAutoHide = _openChildCount > 0;

            // 不抢回置顶：目标程序刚接收了内容，把面板跳到它前面会显得突兀，
            // 也容易出现"面板消失一下又冒出来"。下次唤出时 ShowAnimated 会恢复置顶。
        }
    }

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Ctrl / Shift 单击是 ListBox 的扩展多选，不触发粘贴。
        if (e.ChangedButton != MouseButton.Left ||
            IsInsideButton(e.OriginalSource as DependencyObject) ||
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0 ||
            DateTime.UtcNow < _suppressClickUntil)
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: ClipboardEntry entry })
        {
            ActivateEntry(entry);
        }
    }

    private void Card_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: ClipboardEntry entry } element)
        {
            ShowEntryMenu(entry, element, PlacementMode.Mouse);
        }
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ClipboardEntry entry })
        {
            TogglePin(entry);
        }
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ClipboardEntry entry } element)
        {
            ShowEntryMenu(entry, element, PlacementMode.Bottom);
        }
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e) => RequestClear();

    private void CancelClear_Click(object sender, RoutedEventArgs e) =>
        ConfirmOverlay.Visibility = Visibility.Collapsed;

    private void ConfirmClear_Click(object sender, RoutedEventArgs e)
    {
        ConfirmOverlay.Visibility = Visibility.Collapsed;

        if (IsTrashView)
        {
            var purged = _store.PurgeAllDeleted();
            ShowToast(purged == 0 ? L10n.T("toast.trashEmpty") : L10n.F("toast.purgedCount", purged));
            return;
        }

        var count = _store.ClearUnpinned();
        ShowToast(count == 0 ? L10n.T("toast.noUnpinned") : L10n.F("toast.clearedCount", count), allowUndo: count > 0);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => HideAnimated();

    private void FilterTab_Checked(object sender, RoutedEventArgs e)
    {
        // 即使界面还没准备好也要记下当前页签，面板显示时指示条才知道该放在哪。
        if (sender is RadioButton tab)
        {
            _currentTab = tab;
        }

        if (!_ready || sender is not RadioButton { Tag: string tag })
        {
            return;
        }

        _kindFilter = tag;
        IsTrashView = tag == "trash";

        // 先切内容再动指示条：内容重建本身是同步的，指示条动画由合成线程继续跑，
        // 不会出现"指示条先动、内容半秒后才换"的割裂感。
        var started = Stopwatch.GetTimestamp();
        ApplyFilterChange();
        UpdateTabIndicator(true);
        FocusFirstEntry();

        // 同步刷新只覆盖了过滤本身，真正卡顿通常在容器重建和布局。
        // 排到 Loaded 优先级再量一次，这个阶段布局已经完成、还没开始画。
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            if (ms > 16)
            {
                Log.Warn($"切页到布局完成 {ms:0.0} ms（{_kindFilter}，{_shownCount} 项）");
            }
        }));
    }

    private void ApplyFilterChange()
    {
        StopScrollAnimation();
        var started = Stopwatch.GetTimestamp();

        // 重排会让列表容器整体重建，滚动位置可能被夹到一个中间值。
        // 切页后统一回到顶部，避免"新列表停在旧列表的偏移量上"这种跳变。
        RebuildList(resetScroll: true);

        // 切换分类超过一帧（约 16ms）就记一笔，便于定位卡顿到底来自数据还是渲染。
        var elapsedMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        if (elapsedMs > 16)
        {
            Log.Warn($"切换分类耗时 {elapsedMs:0.0} ms（{_kindFilter}，{_store.Entries.Count} 条）");
        }
    }

    /// <summary>
    /// 把选中指示条移动到当前页签下方。
    /// 用 RenderTransform 做位移，不改动布局，动画跑在合成线程上所以比较顺。
    /// </summary>
    private void UpdateTabIndicator(bool animate)
    {
        var tab = _currentTab;
        if (tab is null)
        {
            return;
        }

        // 面板第一次显示时标签可能还没完成布局，等布局后再算。
        // 用标记去重，避免窗口隐藏期间反复排队。
        if (tab.ActualWidth <= 0)
        {
            if (!_indicatorPending)
            {
                _indicatorPending = true;
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Loaded,
                    new Action(() =>
                    {
                        _indicatorPending = false;
                        UpdateTabIndicator(animate);
                    }));
            }

            return;
        }

        double target;
        try
        {
            var origin = tab.TransformToAncestor(TabHost).Transform(new Point(0, 0));
            target = origin.X + (tab.ActualWidth - IndicatorWidth) / 2;
        }
        catch (InvalidOperationException)
        {
            // 标签尚未接入视觉树时拿不到变换关系，等下一轮布局再试。
            return;
        }

        TabIndicatorShift.BeginAnimation(TranslateTransform.XProperty, null);

        if (!animate)
        {
            TabIndicatorShift.X = target;
            return;
        }

        // 指示条比列表内容晚一步启动，240ms 的缓动会显得"内容已经换完、指示条还在追"。
        // 缩短到 130ms，接近系统分段控件的响应速度。
        var animation = new DoubleAnimation(TabIndicatorShift.X, target, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        animation.Smooth();

        animation.Completed += (_, _) =>
        {
            TabIndicatorShift.BeginAnimation(TranslateTransform.XProperty, null);
            TabIndicatorShift.X = target;
        };

        TabIndicatorShift.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    /// <summary>
    /// 面板是托盘常驻的工具窗：Alt+F4 只收起，不真正关闭。
    /// 一旦关闭，App 里缓存的窗口实例仍指向已关闭对象，热键唤出时 EnsureHandle 会抛异常，
    /// 面板就再也打不开了。退出程序时由 App 调 <see cref="CloseForExit"/> 放行。
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HideAnimated();
        }

        base.OnClosing(e);
    }

    /// <summary>真正关闭窗口。仅供 App 退出流程调用。</summary>
    internal void CloseForExit()
    {
        _allowClose = true;
        Close();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch
        {
            // 鼠标已经松开时 DragMove 会抛异常，忽略即可。
        }
    }
}
