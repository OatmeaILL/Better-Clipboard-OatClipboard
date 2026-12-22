using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using OatClipboard.Core;
using OatClipboard.Tray;
using OatClipboard.UI;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace OatClipboard;

public partial class App : Application
{
    private const string MutexName = "OatClipboard.SingleInstance";
    private const string ShowEventName = "OatClipboard.ShowPopup";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private Task? _showListener;
    private AppSettings _settings = null!;
    private HistoryStore _store = null!;
    private CaptureService? _capture;
    private MessageWindow? _messageWindow;
    private MainWindow? _window;
    private SettingsWindow? _settingsWindow;
    private Forms.NotifyIcon? _trayIcon;
    private Drawing.Icon? _trayIconImage;
    private Forms.ContextMenuStrip? _trayMenu;
    private HotkeyPreset _hotkey = HotkeyPreset.AltV;
    private bool _clipboardPaused;

    /// <summary>打开面板前的前台窗口，用于把粘贴送回原程序。</summary>
    private IntPtr _targetWindow;
    private DateTime _lastTrayClick;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 拖放位图会在临时目录留一份 PNG，启动时清掉一天前的旧文件。
        CleanDragCache();

        // 任何未处理异常都要留下痕迹：托盘程序静默消失最难排查。
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("未处理异常导致进程退出", args.ExceptionObject as Exception);

        _mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            // 已有实例在运行：把面板唤起来，然后本进程安静退出。
            _mutex.Dispose();
            _mutex = null;
            SignalExistingInstance();
            Shutdown();
            return;
        }

        _settings = AppSettings.Load();
        PerformanceMode.Enabled = _settings.LowPerformanceMode;
        if (PerformanceMode.Enabled)
        {
            Log.Info("低性能模式已开启");
        }
        L10n.SetLanguage(_settings.Language);
        L10n.LanguageChanged += OnLanguageChanged;
        ThemeManager.Initialize(ThemeManager.Parse(_settings.Theme));

        _store = new HistoryStore(_settings);
        _store.Load();

        // 启动清理：先按设置清空未置顶历史，再处理超过保留天数的条目。
        if (_settings.ClearOnStartup)
        {
            var cleared = _store.ClearUnpinned();
            Log.Info($"启动时自动清空未置顶历史：{cleared} 条（已移入回收站）");
        }

        _store.ExpireOldEntries(_settings.RetentionDays);
        _store.ExpireTrash(_settings.TrashRetentionDays);
        // 按当前图片缓存上限和条数上限检查一次（设置里改小上限后重启即生效）。
        _store.EnforceLimits();

        _capture = new CaptureService(_store);
        _capture.SetExcludedProcesses(_settings.ExcludedProcesses);
        _capture.BackfillFilePreviews();

        // 面板没打开时没有任何窗口在管内存：只要后台有新的复制（尤其是大图），
        // 就在 60 秒后把闲置工作集还给系统。条件会在真正回收前再确认一次。
        _store.EntriesChanged += (_, _) =>
        {
            if (_window is null || !_window.IsVisible)
            {
                MemoryTrim.ScheduleLater(() => _window is null || !_window.IsVisible);
            }
        };

        _messageWindow = new MessageWindow();
        _messageWindow.ClipboardUpdated += () => _capture.HandleClipboardUpdate();
        _messageWindow.HotkeyPressed += ShowPopup;
        _messageWindow.WinVPressed += ShowPopup;

        CreateTrayIcon();
        ApplyHotkey(HotkeyPresets.FromId(_settings.Hotkey), false);
        ApplyWinVOverride();

        WarnIfStorageNotWritable();

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showListener = Task.Run(ListenForShowRequests);

        Log.Info("OatClipboard 已启动");

        // 带上 --show 时启动即打开面板，便于自测和做快捷方式。
        if (e.Args.Any(argument => argument.Equals("--show", StringComparison.OrdinalIgnoreCase)))
        {
            Dispatcher.BeginInvoke(new Action(ShowPopup));
            return;
        }

        // 启动空闲时预先把主面板构造好并排一次列表，把 XAML 解析与首次布局从
        // 第一次唤出里挪走，否则首次唤出会卡一下、入场动画也来不及播。
        // 低性能模式本来就关闭动画，不必为了首次唤出常驻一份面板占内存。
        if (!PerformanceMode.Enabled)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (_window is null && !Dispatcher.HasShutdownStarted)
                {
                    EnsureWindow().Prewarm();
                    // 预热完长期不唤出时把工作集还回去，避免常驻内存看着涨了一截。
                    MemoryTrim.ScheduleLater(() => _window is null || !_window.IsVisible);
                }
            }));
        }
    }

    /// <summary>拖放位图时会在 data\drag 留 PNG，只清一天前的，避免无限堆积。</summary>
    private static void CleanDragCache()
    {
        try
        {
            // 拖放导出的临时 PNG 现在放在程序目录 data\drag 下，清理一天前的旧文件。
            var directory = AppPaths.DragDir;
            if (!Directory.Exists(directory))
            {
                return;
            }

            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var file in Directory.GetFiles(directory, "*.png"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
            // 临时缓存清理失败不影响启动。
        }
    }

    /// <summary>
    /// 界面异常时记录日志并保持托盘存活，避免因为一条数据渲染失败就让整个程序消失。
    /// 进程级异常无法恢复，只记录。
    /// </summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("界面线程未处理异常", e.Exception);

        try
        {
            _trayIcon?.ShowBalloonTip(
                5000,
                L10n.T("app.errorTitle"),
                L10n.T("app.errorBody"),
                Forms.ToolTipIcon.Warning);
        }
        catch
        {
            // 提示失败就算了，日志已经写了。
        }

        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _store?.FlushSync();
        _messageWindow?.Dispose();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }

        _trayIconImage?.Dispose();
        _trayMenu?.Dispose();
        _window?.CloseForExit();

        // 用户开启接管且程序会开机自启时保留注册表里的 DisabledHotkeys 设置：
        // 否则下次登录时资源管理器会先占回 Win+V，本程序启动时注册失败，接管就永久断了。
        // 只有关闭了接管，或没有开机自启（下次登录已无程序接管）时才还原注册表，
        // 避免系统 Win+V 长期失效。当前会话不重启资源管理器，退出提示已说明这一点。
        if (_settings is not null && ExplorerHotkeys.IsWinVDisabled() &&
            (!_settings.OverrideWinV || !StartupManager.IsEnabled))
        {
            ExplorerHotkeys.SetWinVDisabled(false);
        }

        try
        {
            _showEvent?.Set();
        }
        catch
        {
            // 监听任务可能已经结束。
        }

        _showEvent?.Dispose();

        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // 互斥量可能已释放。
            }

            _mutex.Dispose();
        }

        Log.Info("OatClipboard 已退出");
        base.OnExit(e);
    }

    private MainWindow EnsureWindow()
    {
        if (_window is not null)
        {
            return _window;
        }

        var window = new MainWindow(_store);
        // 万一窗口被别的路径关掉，清掉缓存，下次唤出重建，
        // 而不是继续复用已关闭的实例（EnsureHandle 会直接抛异常）。
        window.Closed += (_, _) => _window = null;
        _window = window;
        return window;
    }

    /// <summary>设置窗口直接读写这份配置。</summary>
    public AppSettings Settings => _settings;

    /// <summary>历史数据源，设置窗口的导出 / 导入需要先 Flush 或合并。</summary>
    public HistoryStore Store => _store;

    public bool IsClipboardPaused => _clipboardPaused;

    /// <summary>暂停 / 恢复剪贴板记录（仅本次运行有效，不写配置）。</summary>
    public void SetClipboardPaused(bool paused)
    {
        _clipboardPaused = paused;
        if (_capture is not null)
        {
            _capture.Paused = paused;
        }

        Log.Info(paused ? "已暂停记录剪贴板" : "已恢复记录剪贴板");
    }

    /// <summary>保存“排除的应用”进程名列表并即时生效。</summary>
    public void SetExcludedProcesses(IEnumerable<string> names)
    {
        _settings.ExcludedProcesses = names
            .Select(AppSettings.NormalizeProcessName)
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .ToList();
        _settings.Save();
        _capture?.SetExcludedProcesses(_settings.ExcludedProcesses);
        Log.Info($"排除的应用数设为 {_settings.ExcludedProcesses.Count}");
    }

    /// <summary>搜索时是否只匹配标题与文件名。</summary>
    public void SetSearchTitleOnly(bool enabled)
    {
        _settings.SearchTitleOnly = enabled;
        _settings.Save();
        Log.Info(enabled ? "已开启仅搜索标题与文件名" : "已关闭仅搜索标题与文件名");
        _window?.RefreshSearch();
    }

    /// <summary>导出历史到 zip（先在界面线程落盘索引，再后台打包）。</summary>
    public async Task<(bool Ok, string Message)> ExportHistoryAsync(string path)
    {
        try
        {
            _store.FlushSync();
            var snapshot = _store.SnapshotEntries();
            var ok = await Task.Run(() => _store.ExportArchive(path, snapshot));
            return (ok, ok ? L10n.T("toast.exported") : L10n.T("toast.exportFailed"));
        }
        catch (Exception ex)
        {
            Log.Error("导出历史失败", ex);
            return (false, L10n.T("toast.exportFailed"));
        }
    }

    /// <summary>从 zip 导入历史并合并到当前历史（后台解包，界面线程合并）。</summary>
    public async Task<(bool Ok, int Added, int Skipped)> ImportHistoryAsync(string path)
    {
        try
        {
            var list = await Task.Run(() => _store.ReadArchive(path));
            if (list is null)
            {
                return (false, 0, 0);
            }

            var added = _store.MergeImported(list, out var skipped);
            if (added > 0)
            {
                // 导入可能让条目数/缓存体积超过上限：立刻按规则淘汰，而不是等下一条复制触发。
                _store.EnforceLimits();
            }

            return (true, added, skipped);
        }
        catch (Exception ex)
        {
            Log.Error("导入历史失败", ex);
            return (false, 0, 0);
        }
    }

    /// <summary>当前真正注册成功的快捷键。</summary>
    public HotkeyPreset CurrentHotkey => _hotkey;

    public bool IsStartupEnabled => StartupManager.IsEnabled;

    public void SetStartup(bool enabled)
    {
        if (!StartupManager.SetEnabled(enabled))
        {
            _trayIcon?.ShowBalloonTip(
                4000,
                L10n.T("app.title"),
                L10n.T("app.startupFailed"),
                Forms.ToolTipIcon.Warning);
        }
    }

    public void SetPreviewBatchSize(int size)
    {
        _settings.PreviewBatchSize = Math.Clamp(size, 1, 200);
        _settings.Save();
        Log.Info($"缩略图预览每批数量设为 {_settings.PreviewBatchSize}");
    }

    /// <summary>设置保留天数并立即执行一次清理；0 表示不按时间清理。</summary>
    public void SetRetentionDays(int days)
    {
        _settings.RetentionDays = Math.Clamp(days, 0, 3650);
        _settings.Save();

        var moved = _store.ExpireOldEntries(_settings.RetentionDays);
        var suffix = moved > 0 ? $"，已移入回收站 {moved} 条" : string.Empty;
        Log.Info($"保留天数设为 {_settings.RetentionDays} 天{suffix}");
    }

    /// <summary>按时间清理时是否每次只处理最早一天。</summary>
    public void SetRetentionOldestDayOnly(bool enabled)
    {
        _settings.RetentionOldestDayOnly = enabled;
        _settings.Save();

        if (enabled)
        {
            // 切到新模式后按新规则先清一次，否则要等下次定时器才生效。
            _store.ExpireOldEntries(_settings.RetentionDays);
            _store.ExpireTrash(_settings.TrashRetentionDays);
        }

        Log.Info(enabled ? "按时间清理改为每次只清最早一天" : "按时间清理改为一次清理全部超期");
    }

    /// <summary>设置图片缓存上限（MB）并立即按新上限淘汰最旧的图片缓存。</summary>
    public void SetBlobLimitMB(int megabytes)
    {
        var clamped = Math.Clamp(megabytes, 16, 10240);
        _settings.MaxBlobBytes = (long)clamped * 1024 * 1024;
        _settings.Save();
        _store.EnforceLimits();
        Log.Info($"图片缓存上限设为 {clamped} MB");
    }

    public void SetClearOnStartup(bool enabled)
    {
        _settings.ClearOnStartup = enabled;
        _settings.Save();
        Log.Info(enabled ? "已开启启动时清空未置顶历史" : "已关闭启动时清空未置顶历史");
    }

    /// <summary>开关"自动折叠旧日期"并让主面板立刻按新设置重排。</summary>
    public void SetAutoCollapseDays(bool enabled)
    {
        _settings.AutoCollapseDays = enabled;
        _settings.Save();
        Log.Info(enabled ? "已开启旧日期自动折叠" : "已关闭旧日期自动折叠");
        _window?.RefreshDayGrouping();
    }

    /// <summary>低性能模式：关闭平滑滚动与进出场动画，滚动期间不加载缩略图。</summary>
    public void SetLowPerformanceMode(bool enabled)
    {
        _settings.LowPerformanceMode = enabled;
        _settings.Save();
        PerformanceMode.Enabled = enabled;
        Log.Info(enabled ? "已开启低性能模式" : "已关闭低性能模式");
    }

    /// <summary>设置回收站保留天数并立即清理一次；0 表示不按时间清理。</summary>
    public void SetTrashRetentionDays(int days)
    {
        _settings.TrashRetentionDays = Math.Clamp(days, 0, 3650);
        _settings.Save();

        var purged = _store.ExpireTrash(_settings.TrashRetentionDays);
        var suffix = purged > 0 ? $"，已彻底删除 {purged} 条" : string.Empty;
        Log.Info($"回收站保留天数设为 {_settings.TrashRetentionDays} 天{suffix}");
    }

    /// <summary>设置窗口是否已经打开。</summary>
    public bool HasSettingsWindow => _settingsWindow is not null;

    /// <summary>当前会话是否真的接管着 Win+V。</summary>
    public bool IsWinVTaken => _messageWindow?.WinVRegistered == true;

    /// <summary>
    /// 打开设置窗口；已经打开就只是激活它。必须在界面线程调用。
    /// anchor 是参照窗口句柄：给了就摆到它右侧（和文本预览、缩略图窗一致），不给就居中。
    /// </summary>
    public void ShowSettings(Action? onClosed = null, IntPtr? anchor = null)
    {
        if (_settingsWindow is not null)
        {
            // 已打开时也要登记新的关闭回调：调用方（主面板）可能为这次激活补了一次子窗口计数，
            // 窗口关闭时要按同样的次数归还，否则主面板的自动收起会被永久抑制。
            if (onClosed is not null)
            {
                _settingsWindow.Closed += (_, _) => onClosed();
            }

            _settingsWindow.Activate();
            return;
        }

        var window = new SettingsWindow(this);
        _settingsWindow = window;
        window.Closed += (_, _) =>
        {
            _settingsWindow = null;
            onClosed?.Invoke();
        };

        if (anchor is not { } reference)
        {
            // 从托盘菜单打开：没有参照物，居中。
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Show();
        }
        else
        {
            // 先拿到句柄摆好位置再显示，避免窗口先出现在别处再跳过来。
            var handle = new WindowInteropHelper(window).EnsureHandle();
            ScreenPlacement.PlaceRightOf(handle, reference, 6);
            window.Show();

            // Show 之后 WPF 会重新调整一次 Z 序，这里再取消一次置顶。
            ScreenPlacement.MakeNonTopmost(handle);
        }

        window.Activate();
    }

    /// <summary>按设置安装或卸载 Win+V 接管。</summary>
    private void ApplyWinVOverride()
    {
        if (_messageWindow is null)
        {
            return;
        }

        if (!_settings.OverrideWinV)
        {
            _messageWindow.UnregisterWinV();
            return;
        }

        if (_messageWindow.RegisterWinV())
        {
            return;
        }

        // 启动注册失败的常见原因：资源管理器还占着 Win+V（注册表开关未生效/未重启资源管理器），
        // 或其它程序临时占用。这里不覆盖用户保存的偏好设置（OverrideWinV 保持原值），
        // 下次启动继续尝试；界面按实际注册结果展示开关状态，并提示用户到设置里重新开启。
        if (ExplorerHotkeys.IsWinVDisabled())
        {
            ExplorerHotkeys.SetWinVDisabled(false);
            Log.Warn("启动接管 Win+V 失败，已恢复资源管理器的 Win+V 注册表开关");
        }

        _trayIcon?.ShowBalloonTip(
            6000,
            L10n.T("app.winvNotTakenTitle"),
            L10n.T("app.winvNotTakenBody"),
            Forms.ToolTipIcon.Info);
    }

    public async Task SetOverrideWinV(bool enabled)
    {
        if (enabled)
        {
            await EnableWinVOverride();
        }
        else
        {
            await DisableWinVOverride();
        }
    }

    /// <summary>
    /// Win+字母 是资源管理器的系统热键，普通 RegisterHotKey 会被占用（错误 1409）。
    /// 唯一干净的做法是用 Explorer 的 DisabledHotkeys 开关把它释放出来，重启资源管理器后再注册。
    /// 这一步会关闭已打开的文件夹窗口，所以必须先征得用户同意。
    /// </summary>
    private async Task EnableWinVOverride()
    {
        // 先直接试注册：不少机器上 Win+V 并没有被资源管理器占着，
        // 这种情况既不用改注册表，也不用重启资源管理器，也不会有任何打扰。
        if (_messageWindow?.RegisterWinV() == true)
        {
            ActivateWinVOverride();
            return;
        }

        var confirm = Forms.MessageBox.Show(
            L10n.T("app.winvConfirmBody"),
            L10n.T("app.winvConfirmTitle"),
            Forms.MessageBoxButtons.YesNo,
            Forms.MessageBoxIcon.Question,
            Forms.MessageBoxDefaultButton.Button2);

        if (confirm != Forms.DialogResult.Yes)
        {
            return;
        }

        if (!ExplorerHotkeys.SetWinVDisabled(true))
        {
            Forms.MessageBox.Show(
                L10n.T("app.winvRegFailed"),
                L10n.T("app.winvConfirmTitle"),
                Forms.MessageBoxButtons.OK,
                Forms.MessageBoxIcon.Warning);
            return;
        }

        Log.Info("已禁用资源管理器的 Win+V，准备重启资源管理器");
        await ExplorerHotkeys.RestartExplorerAsync();

        if (_messageWindow?.RegisterWinV() == true)
        {
            ActivateWinVOverride();
            return;
        }

        // 注册仍失败：回滚注册表，避免系统 Win+V 被白白禁用。
        Log.Warn("重启资源管理器后仍无法注册 Win+V，已回滚注册表");
        ExplorerHotkeys.SetWinVDisabled(false);
        _settings.OverrideWinV = false;
        _settings.Save();
        Forms.MessageBox.Show(
            L10n.T("app.winvStillFailed"),
            L10n.T("app.winvConfirmTitle"),
            Forms.MessageBoxButtons.OK,
            Forms.MessageBoxIcon.Warning);
    }

    /// <summary>接管成功后的统一收尾：落盘设置并提示。两条成功路径（免重启 / 重启后）共用。</summary>
    private void ActivateWinVOverride()
    {
        _settings.OverrideWinV = true;
        _settings.Save();
        _trayIcon?.ShowBalloonTip(
            5000,
            L10n.T("app.winvTakenTitle"),
            L10n.T("app.winvTakenBody"),
            Forms.ToolTipIcon.Info);
    }

    private async Task DisableWinVOverride()
    {
        _messageWindow?.UnregisterWinV();
        _settings.OverrideWinV = false;
        _settings.Save();

        if (!ExplorerHotkeys.IsWinVDisabled())
        {
            _trayIcon?.ShowBalloonTip(4000, L10n.T("app.winvStoppedTitle"), L10n.T("app.winvStoppedBody"), Forms.ToolTipIcon.Info);
            return;
        }

        var confirm = Forms.MessageBox.Show(
            L10n.T("app.restoreBody"),
            L10n.T("app.restoreTitle"),
            Forms.MessageBoxButtons.YesNo,
            Forms.MessageBoxIcon.Question,
            Forms.MessageBoxDefaultButton.Button1);

        if (confirm != Forms.DialogResult.Yes)
        {
            _trayIcon?.ShowBalloonTip(5000, L10n.T("app.winvStoppedTitle"), L10n.T("app.winvStoppedKeptBody"), Forms.ToolTipIcon.Info);
            return;
        }

        ExplorerHotkeys.SetWinVDisabled(false);
        await ExplorerHotkeys.RestartExplorerAsync();
        _trayIcon?.ShowBalloonTip(4000, L10n.T("app.winvStoppedTitle"), L10n.T("app.restoredBody"), Forms.ToolTipIcon.Info);
    }

    /// <summary>数据目录不可写时必须让用户知道，否则历史会在无声无息中丢失。</summary>
    private void WarnIfStorageNotWritable()
    {
        try
        {
            AppPaths.EnsureDirectories();
            var probe = Path.Combine(AppPaths.DataDir, ".write-probe");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            Log.Error("数据目录不可写", ex);
            _trayIcon?.ShowBalloonTip(
                10000,
                L10n.T("app.storageTitle"),
                L10n.F("app.storageBody", AppPaths.DataDir),
                Forms.ToolTipIcon.Warning);
        }
    }

    private void ShowPopup()
    {
        if (Dispatcher.HasShutdownStarted)
        {
            return;
        }

        // 面板马上要显示，取消尚未执行的空闲回收，避免刚回收完又换页。
        MemoryTrim.Cancel();

        // 面板显示前的前台窗口，就是用户想粘贴回去的程序。
        // 从任务栏点开时前台是任务栏本身，没有可粘贴的内容，此时沿用上一次记住的目标。
        // 本方法可能由 Win+V 的钩子线程调用，所以这里只做轻量计算，界面操作全部转给 UI 线程。
        var foreground = InputSender.GetForeground();
        var target = _targetWindow;
        if (InputSender.IsUsableTarget(foreground) && !InputSender.IsShellSurface(foreground))
        {
            target = foreground;
        }

        _targetWindow = target;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            var window = EnsureWindow();
            window.SetTargetWindow(target);
            window.ShowAnimated();
        }));
    }

    /// <summary>优先用设置里的快捷键；被占用时依次尝试其余候选，并提示用户。</summary>
    public void ApplyHotkey(HotkeyPreset preferred, bool persist)
    {
        if (_messageWindow is null)
        {
            return;
        }

        var candidates = new[] { preferred }
            .Concat(Enum.GetValues<HotkeyPreset>().Where(preset => preset != preferred));

        foreach (var candidate in candidates)
        {
            if (!_messageWindow.RegisterHotkey(candidate))
            {
                continue;
            }

            _hotkey = candidate;
            // 启动时的临时回退不覆盖用户保存的首选组合：被别的软件临时占用不应永久改掉设置。
            if (persist)
            {
                _settings.Hotkey = candidate.ToId();
                _settings.Save();
            }

            if (candidate != preferred)
            {
                _trayIcon?.ShowBalloonTip(
                    4000,
                    L10n.T("app.hotkeyBusyTitle"),
                    L10n.F("app.hotkeyBusyBody", candidate.ToDisplay()),
                    Forms.ToolTipIcon.Info);
            }

            return;
        }

        _trayIcon?.ShowBalloonTip(
            6000,
            L10n.T("app.hotkeyNoneTitle"),
            L10n.T("app.hotkeyNoneBody"),
            Forms.ToolTipIcon.Warning);
    }

    public void SetTheme(AppThemeMode mode)
    {
        ThemeManager.SetMode(mode);
        _settings.Theme = ThemeManager.ToId(mode);
        _settings.Save();
    }

    private void CreateTrayIcon()
    {
        _trayIconImage = TrayIconFactory.Create();

        _trayMenu = new Forms.ContextMenuStrip();
        BuildTrayMenu();

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _trayIconImage,
            Text = L10n.T("tray.tooltip"),
            ContextMenuStrip = _trayMenu,
            Visible = true
        };

        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button != Forms.MouseButtons.Left)
            {
                return;
            }

            var now = DateTime.UtcNow;
            if ((now - _lastTrayClick).TotalMilliseconds < 250)
            {
                return;
            }

            _lastTrayClick = now;
            ShowPopup();
        };
    }

    /// <summary>托盘菜单项都是静态文本，切换语言后整体重建一遍。</summary>
    private void BuildTrayMenu()
    {
        if (_trayMenu is null)
        {
            return;
        }

        _trayMenu.Items.Clear();

        var openItem = new Forms.ToolStripMenuItem(L10n.T("tray.open"));
        openItem.Click += (_, _) => ShowPopup();

        var pauseItem = new Forms.ToolStripMenuItem(L10n.T("tray.pause"))
        {
            Checked = _clipboardPaused
        };
        pauseItem.Click += (_, _) =>
        {
            SetClipboardPaused(!_clipboardPaused);
            pauseItem.Checked = _clipboardPaused;
        };

        // 快捷键、主题、开机启动、接管 Win+V 全部搬进设置窗口，托盘只留入口。
        var settingsItem = new Forms.ToolStripMenuItem(L10n.T("tray.settings"));
        settingsItem.Click += (_, _) => Dispatcher.BeginInvoke(() => ShowSettings());

        var clearItem = new Forms.ToolStripMenuItem(L10n.T("tray.clear"));
        clearItem.Click += (_, _) => Dispatcher.BeginInvoke(() => EnsureWindow().RequestClear());

        var exitItem = new Forms.ToolStripMenuItem(L10n.T("tray.exit"));
        exitItem.Click += (_, _) =>
        {
            // 接管 Win+V 时，注册表会一直禁用系统快捷键。
            // 退出后程序不在，Win+V 就没有响应了，这里必须提醒，避免用户以为键盘坏了。
            if (IsWinVTaken)
            {
                var result = Forms.MessageBox.Show(
                    L10n.T("app.exitBody"),
                    L10n.T("app.exitTitle"),
                    Forms.MessageBoxButtons.YesNo,
                    Forms.MessageBoxIcon.Question,
                    Forms.MessageBoxDefaultButton.Button2);

                if (result != Forms.DialogResult.Yes)
                {
                    return;
                }
            }

            Shutdown();
        };

        _trayMenu.Items.AddRange(new Forms.ToolStripItem[]
        {
            openItem,
            pauseItem,
            settingsItem,
            new Forms.ToolStripSeparator(),
            clearItem,
            new Forms.ToolStripSeparator(),
            exitItem
        });
    }

    /// <summary>语言变化后重建托盘菜单，并让主面板刷新文案。</summary>
    private void OnLanguageChanged()
    {
        BuildTrayMenu();
        if (_trayIcon is not null)
        {
            _trayIcon.Text = L10n.T("tray.tooltip");
        }

        _window?.RefreshLanguage();
    }

    /// <summary>由设置窗口调用：切换界面语言并落盘。</summary>
    public void SetLanguage(string language)
    {
        _settings.Language = language;
        _settings.Save();
        L10n.SetLanguage(language);
    }

    private void SignalExistingInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var handle))
            {
                using (handle)
                {
                    handle.Set();
                }
            }
        }
        catch
        {
            // 第一个实例可能正在退出。
        }
    }

    private void ListenForShowRequests()
    {
        var handle = _showEvent;
        if (handle is null)
        {
            return;
        }

        while (true)
        {
            try
            {
                if (!handle.WaitOne())
                {
                    return;
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (Dispatcher.HasShutdownStarted)
            {
                return;
            }

            ShowPopup();
        }
    }
}
