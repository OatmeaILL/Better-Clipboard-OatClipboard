using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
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
    private readonly ICollectionView _view;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _searchTimer;
    private readonly TranslateTransform _panelShift = new();
    private readonly DispatcherTimer _scrollTimer;

    /// <summary>已打开的子窗口，键是"类型:条目 id"，用于避免同一预览重复弹窗。</summary>
    private readonly Dictionary<string, Window> _childWindows = new();

    private string _kindFilter = "all";
    private string _searchText = string.Empty;
    private bool _ready;
    private bool _isHiding;
    private bool _suppressAutoHide;
    private bool _fileStateRunning;

    /// <summary>滚轮平滑滚动：目标位置、当前画面位置、动画起点。</summary>
    private ScrollViewer? _listScroll;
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

    public MainWindow(HistoryStore store)
    {
        InitializeComponent();

        _store = store;
        DataContext = store;

        _view = CollectionViewSource.GetDefaultView(store.Entries);
        _view.Filter = FilterEntry;

        // 滚动缓动用固定 15ms 的定时器推进，避免在渲染回调里改滚动位置造成重入。
        _scrollTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(15)
        };
        _scrollTimer.Tick += OnScrollTick;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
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

        store.EntriesChanged += (_, _) => UpdateStatus();

        // 删除/恢复不改变集合本身，需要主动重新过滤视图。
        store.EntryStateChanged += () =>
        {
            _view.Refresh();
            UpdateStatus();
        };

        _ready = true;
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

        _view.Refresh();
        UpdateStatus();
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

        ConfirmCancel.Content = L10n.T("confirm.cancel");
        SetConfirmText();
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

        AdjustHeight();
        ResetSearch();

        // 先拿到句柄、摆好位置，再显示。窗口一旦可见就藏不住，
        // 先显示再挪动会看到它从默认位置跳到鼠标处——第一次唤出时的抖动就是这么来的。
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
        PrewarmThumbnails();

        StartEnterAnimation();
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
        var work = SystemParameters.WorkArea;
        Height = Math.Min(DefaultHeight, Math.Max(320, work.Height - 24));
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
        foreach (var entry in _store.Entries)
        {
            entry.InvalidatePreviewCache();
        }

        _view.Refresh();
        UpdateStatus();
        RefreshFileStatesInBackground();
    }

    /// <summary>
    /// 后台预热缩略图：面板打开时在后台全部解好，
    /// 切换分类和滚动时界面线程就不用现解码，不会卡顿。
    /// </summary>
    private void PrewarmThumbnails()
    {
        // 只预热一屏多一点。全量预热会把上千张缩略图一次性解进缓存：
        // 内存直接顶到上限，CPU 也白白解码一堆根本看不到的图。
        // 滚动时转换器会按需解码并进缓存，不会卡。
        var paths = new List<string>();
        foreach (var entry in _store.Entries)
        {
            if (entry.IsDeleted)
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

        if (paths.Count == 0)
        {
            return;
        }

        _ = Task.Run(() => ThumbnailConverter.Prewarm(paths));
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

        var targets = _store.Entries.Where(entry => entry.HasFiles).ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        _fileStateRunning = true;
        _ = Task.Run(() =>
        {
            var results = new (ClipboardEntry Entry, int Missing, int Total, int Directories)[targets.Length];
            try
            {
                for (var index = 0; index < targets.Length; index++)
                {
                    var (missing, total, directories) = targets[index].InspectFiles();
                    results[index] = (targets[index], missing, total, directories);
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

                    foreach (var (entry, missing, total, directories) in results)
                    {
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
        if (EntryList.Items.Count > 0 && EntryList.SelectedIndex < 0)
        {
            EntryList.SelectedIndex = 0;
        }

        EntryList.Focus();
    }

    private bool FilterEntry(object item)
    {
        if (item is not ClipboardEntry entry)
        {
            return false;
        }

        // 回收站与主列表互斥：回收站只显示已删除的条目。
        if (_kindFilter == "trash")
        {
            return entry.IsDeleted && MatchesSearch(entry);
        }

        if (entry.IsDeleted)
        {
            return false;
        }

        switch (_kindFilter)
        {
            case "text" when entry.Kind is not (EntryKind.Text or EntryKind.RichText):
                return false;
            case "image" when !entry.IsImageLike:
                return false;
            case "files" when entry.Kind != EntryKind.Files:
                return false;
            case "pinned" when !entry.IsPinned:
                return false;
        }

        return MatchesSearch(entry);
    }

    private bool MatchesSearch(ClipboardEntry entry)
    {
        if (string.IsNullOrWhiteSpace(_searchText))
        {
            return true;
        }

        var query = _searchText.Trim();
        if (entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            entry.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 超长文本只匹配标题与预览，避免每次按键都全文扫描。
        if (entry.Text is { Length: <= 50000 } text && text.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return entry.Files is not null &&
               entry.Files.Any(path => path.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void UpdateStatus()
    {
        if (!_ready)
        {
            return;
        }

        // 视图已经过滤过了，直接取条目数；再跑一遍 FilterEntry 等于把搜索全文扫描做两次。
        var shown = EntryList.Items.Count;
        var blobBytes = 0L;
        foreach (var entry in _store.Entries)
        {
            if (entry.Kind == EntryKind.Image && entry.Blob is not null)
            {
                blobBytes += entry.Bytes;
            }
        }

        CountText.Text = _kindFilter switch
        {
            "trash" => L10n.F("count.trash", shown),
            "all" => L10n.F("count.all", shown),
            _ => L10n.F("count.filtered", shown, _store.ActiveCount)
        };

        EmptyHint.Text = _kindFilter == "trash"
            ? L10n.T("empty.trash")
            : _store.ActiveCount == 0
                ? L10n.T("empty.history")
                : L10n.T("empty.noMatch");
        EmptyHint.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!_toastTimer.IsEnabled)
        {
            StatusText.Text = L10n.F("status.blobCache", ClipboardEntry.FormatBytes(blobBytes));
        }
    }

    private void ShowToast(string message, bool isError = false)
    {
        StatusText.Text = message;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "DangerBrush" : "TextSecondaryBrush");
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void CopyEntry(ClipboardEntry entry)
    {
        if (!ClipboardWriter.Put(entry, out var message))
        {
            ShowToast(message, true);
            return;
        }

        Log.Info($"已写回剪切板：{entry.Title}");
        HideAnimated();
    }

    /// <summary>
    /// 单击/回车：写入剪切板后隐藏面板，把焦点还给原窗口并自动粘贴一次。
    /// 目标窗口不可用时退化为"只复制"，不会把按键发到别处。
    /// </summary>
    private void PasteEntry(ClipboardEntry entry)
    {
        if (!ClipboardWriter.Put(entry, out var message))
        {
            ShowToast(message, true);
            return;
        }

        Log.Info($"已写回剪切板：{entry.Title}");

        var target = _targetWindow;
        if (!InputSender.IsUsableTarget(target))
        {
            // 没有可粘贴的目标（例如从托盘点开），保持原来的滑出退场。
            HideAnimated();
            return;
        }

        // 立即隐藏，让系统尽快把焦点交还给目标窗口；此时不做退场动画以免拖慢粘贴。
        SuppressAndHide();
        var title = entry.Title;
        Task.Run(() => PasteInto(target, title));
    }

    /// <summary>后台线程：确认焦点确实回到目标窗口之后再发 Ctrl+V。</summary>
    private static void PasteInto(IntPtr target, string title) => InputSender.PasteInto(target, title);

    private void SuppressAndHide()
    {
        StopScrollAnimation();
        _isHiding = false;
        BeginAnimation(LeftProperty, null);
        Panel.BeginAnimation(OpacityProperty, null);
        Panel.Opacity = 1;
        Hide();
    }

    /// <summary>由 App 在每次打开面板前告知：粘贴要把焦点还给哪个窗口。</summary>
    public void SetTargetWindow(IntPtr hwnd) => _targetWindow = hwnd;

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
            SearchBox.Text = string.Empty;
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

    private void CopyPlainText(ClipboardEntry entry)
    {
        if (!ClipboardWriter.PutPlainText(entry, out var message))
        {
            ShowToast(message, true);
            return;
        }

        Log.Info($"已写回纯文本：{entry.Title}");
        HideAnimated();
    }

    private void DeleteEntry(ClipboardEntry entry)
    {
        _store.Remove(entry);
        ShowToast(L10n.T("toast.deleted"));
    }

    private void UndoDelete()
    {
        ShowToast(_store.UndoLastDelete() ? L10n.T("toast.undone") : L10n.T("toast.nothingUndo"));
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
        var sources = all.Where(File.Exists).ToList();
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

            ShowToast(L10n.F("toast.saving", sources.Count));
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

        if (entry.HasFiles)
        {
            // 图片文件和普通文件共用同一套路径操作，区别只在文案。
            var label = entry.ItemCount > 1 ? L10n.T("menu.openFirst") : L10n.T("menu.open");
            menu.Items.Add(CreateMenuItem(label, () => OpenEntry(entry)));
            menu.Items.Add(CreateMenuItem(L10n.T("menu.gallery"), () => ShowGallery(entry)));
        }
        else if (entry.Kind == EntryKind.Image)
        {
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
            Log.Info($"已用系统默认方式打开：{path}");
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

        var window = new GalleryWindow(entry, _store.Settings.PreviewBatchSize, _store, _targetWindow)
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
        var count = EntryList.Items.Count;
        if (count == 0)
        {
            return;
        }

        var index = EntryList.SelectedIndex < 0
            ? 0
            : Math.Clamp(EntryList.SelectedIndex + delta, 0, count - 1);

        EntryList.SelectedIndex = index;
        EntryList.ScrollIntoView(EntryList.Items[index]);
    }

    /// <summary>滚轮每一格滚动的像素数。</summary>
    private const double WheelStep = 110;

    /// <summary>一次滚动的缓动时长。</summary>
    private const int ScrollDurationMs = 160;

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

        if (!_scrollAnimating)
        {
            _scrollCurrent = viewer.VerticalOffset;
            _scrollTarget = _scrollCurrent;
            _scrollAnimating = true;
            _scrollTimer.Start();
        }

        _scrollFrom = _scrollCurrent;
        _scrollStartTicks = Stopwatch.GetTimestamp();
        _scrollTarget = Math.Clamp(_scrollTarget - e.Delta / 120.0 * WheelStep, 0, viewer.ScrollableHeight);
        e.Handled = true;
    }

    private void OnScrollTick(object? sender, EventArgs e)
    {
        var viewer = _listScroll;
        if (viewer is null)
        {
            StopScrollAnimation();
            return;
        }

        var elapsedMs = (Stopwatch.GetTimestamp() - _scrollStartTicks) * 1000.0 / Stopwatch.Frequency;
        var progress = Math.Clamp(elapsedMs / ScrollDurationMs, 0, 1);
        var eased = 1 - Math.Pow(1 - progress, 3);
        _scrollCurrent = _scrollFrom + (_scrollTarget - _scrollFrom) * eased;
        viewer.ScrollToVerticalOffset(_scrollCurrent);

        if (progress >= 1)
        {
            StopScrollAnimation();
        }
    }

    private void StopScrollAnimation()
    {
        _scrollAnimating = false;
        _scrollTimer.Stop();
    }

    private ScrollViewer? FindListScrollViewer()
    {
        if (_listScroll is not null)
        {
            return _listScroll;
        }

        _listScroll = FindVisualChild<ScrollViewer>(EntryList);
        return _listScroll;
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

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (!_suppressAutoHide)
        {
            HideAnimated();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var inSearch = SearchBox.IsKeyboardFocusWithin;
        var control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        switch (e.Key)
        {
            case Key.Escape:
                if (ConfirmOverlay.Visibility == Visibility.Visible)
                {
                    ConfirmOverlay.Visibility = Visibility.Collapsed;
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

            case Key.F when control:
                ExpandSearch();
                e.Handled = true;
                return;

            case Key.Z when control:
                UndoDelete();
                e.Handled = true;
                return;
        }

        // 搜索框里的 Delete 和数字键交给文本框自己处理。
        if (inSearch)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Delete:
                if (EntryList.SelectedItem is ClipboardEntry entry)
                {
                    DeleteEntry(entry);
                }

                e.Handled = true;
                break;

            case >= Key.D1 and <= Key.D9:
                CopyByIndex(e.Key - Key.D1);
                e.Handled = true;
                break;

            case >= Key.NumPad1 and <= Key.NumPad9:
                CopyByIndex(e.Key - Key.NumPad1);
                e.Handled = true;
                break;
        }
    }

    private void CopyByIndex(int index)
    {
        if (index >= 0 && index < EntryList.Items.Count && EntryList.Items[index] is ClipboardEntry entry)
        {
            ActivateEntry(entry);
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
        if (e.ChangedButton != MouseButton.Left ||
            IsInsideButton(e.OriginalSource as DependencyObject) ||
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
        ShowToast(count == 0 ? L10n.T("toast.noUnpinned") : L10n.F("toast.clearedCount", count));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => HideAnimated();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchText = SearchBox.Text;
        ClearSearchButton.Visibility = string.IsNullOrEmpty(_searchText) ? Visibility.Collapsed : Visibility.Visible;

        if (!_ready)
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
        _view.Refresh();
        UpdateStatus();
        if (EntryList.Items.Count > 0)
        {
            EntryList.SelectedIndex = 0;
        }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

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

        if (EntryList.Items.Count > 0)
        {
            EntryList.SelectedIndex = 0;
        }

        // 同步刷新只覆盖了过滤本身，真正卡顿通常在容器重建和布局。
        // 排到 Loaded 优先级再量一次，这个阶段布局已经完成、还没开始画。
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            if (ms > 16)
            {
                Log.Warn($"切页到布局完成 {ms:0.0} ms（{_kindFilter}，{EntryList.Items.Count} 项）");
            }
        }));
    }

    private void ApplyFilterChange()
    {
        StopScrollAnimation();
        var started = Stopwatch.GetTimestamp();

        // 回收站按移入时间倒序，其他视图沿用集合本身的置顶+时间顺序。
        _view.SortDescriptions.Clear();
        if (IsTrashView)
        {
            _view.SortDescriptions.Add(
                new SortDescription(nameof(ClipboardEntry.DeletedUtc), ListSortDirection.Descending));
        }

        _view.Refresh();
        UpdateStatus();

        // 切换分类超过一帧（约 16ms）就记一笔，便于定位卡顿到底来自数据还是渲染。
        var elapsedMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        if (elapsedMs > 16)
        {
            Log.Warn($"切换分类耗时 {elapsedMs:0.0} ms（{_kindFilter}，{_store.Entries.Count} 条）");
        }

        // 视图刷新会让列表容器整体重建，滚动位置可能被夹到一个中间值。
        // 切页后统一回到顶部，避免"新列表停在旧列表的偏移量上"这种跳变。
        ResetScrollToTop();
    }

    private void ResetScrollToTop()
    {
        var viewer = FindListScrollViewer();
        if (viewer is not null && viewer.VerticalOffset > 0)
        {
            viewer.ScrollToVerticalOffset(0);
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
