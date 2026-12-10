using System.IO;
using System.Windows;
using System.Windows.Threading;
using MaiCopy.Core;
using MaiCopy.Tray;
using MaiCopy.UI;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace MaiCopy;

public partial class App : Application
{
    private const string MutexName = "MaiCopy.SingleInstance";
    private const string ShowEventName = "MaiCopy.ShowPopup";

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

    /// <summary>打开面板前的前台窗口，用于把粘贴送回原程序。</summary>
    private IntPtr _targetWindow;
    private DateTime _lastTrayClick;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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

        _capture = new CaptureService(_store);
        _capture.BackfillFilePreviews();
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

        Log.Info("MaiCopy 已启动");

        // 带上 --show 时启动即打开面板，便于自测和做快捷方式。
        if (e.Args.Any(argument => argument.Equals("--show", StringComparison.OrdinalIgnoreCase)))
        {
            Dispatcher.BeginInvoke(new Action(ShowPopup));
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
                "MaiCopy 遇到问题",
                "面板发生异常，已记录到 data\\log.txt。",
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
        _window?.Close();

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

        Log.Info("MaiCopy 已退出");
        base.OnExit(e);
    }

    private MainWindow EnsureWindow() => _window ??= new MainWindow(_store);

    /// <summary>设置窗口直接读写这份配置。</summary>
    public AppSettings Settings => _settings;

    /// <summary>当前真正注册成功的快捷键。</summary>
    public HotkeyPreset CurrentHotkey => _hotkey;

    public bool IsStartupEnabled => StartupManager.IsEnabled;

    public void SetStartup(bool enabled)
    {
        if (!StartupManager.SetEnabled(enabled))
        {
            _trayIcon?.ShowBalloonTip(
                4000,
                "MaiCopy",
                "无法修改开机启动设置。",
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

    public void SetClearOnStartup(bool enabled)
    {
        _settings.ClearOnStartup = enabled;
        _settings.Save();
        Log.Info(enabled ? "已开启启动时清空未置顶历史" : "已关闭启动时清空未置顶历史");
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

    /// <summary>打开设置窗口；已经打开就只是激活它。必须在界面线程调用。</summary>
    public void ShowSettings(Action? onClosed = null)
    {
        if (_settingsWindow is not null)
        {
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

        window.Show();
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

        // 常见原因：资源管理器还没释放 Win+V（注册表开关未生效或未重启资源管理器）。
        _settings.OverrideWinV = false;
        _settings.Save();
        _trayIcon?.ShowBalloonTip(
            6000,
            "Win + V 尚未接管",
            "需要先在托盘菜单开启「接管 Win + V」，它会禁用系统同名快捷键并重启资源管理器。",
            Forms.ToolTipIcon.Info);
    }

    public void SetOverrideWinV(bool enabled)
    {
        if (enabled)
        {
            EnableWinVOverride();
        }
        else
        {
            DisableWinVOverride();
        }
    }

    /// <summary>
    /// Win+字母 是资源管理器的系统热键，普通 RegisterHotKey 会被占用（错误 1409）。
    /// 唯一干净的做法是用 Explorer 的 DisabledHotkeys 开关把它释放出来，重启资源管理器后再注册。
    /// 这一步会关闭已打开的文件夹窗口，所以必须先征得用户同意。
    /// </summary>
    private void EnableWinVOverride()
    {
        var confirm = Forms.MessageBox.Show(
            "接管 Win + V 需要做两件事：\n\n" +
            "1. 写注册表，禁用资源管理器自带的 Win + V（可随时在托盘菜单恢复）；\n" +
            "2. 重启资源管理器让设置生效。桌面与任务栏会闪一下，已打开的文件夹窗口会关闭。\n\n" +
            "不会影响任何文件，也不会影响正在运行的其他程序。是否继续？",
            "接管 Win + V",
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
                "写入注册表失败，无法接管 Win + V。已保持系统原行为。",
                "接管 Win + V",
                Forms.MessageBoxButtons.OK,
                Forms.MessageBoxIcon.Warning);
            return;
        }

        Log.Info("已禁用资源管理器的 Win+V，准备重启资源管理器");
        ExplorerHotkeys.RestartExplorer();

        if (_messageWindow?.RegisterWinV() == true)
        {
            _settings.OverrideWinV = true;
            _settings.Save();
            _trayIcon?.ShowBalloonTip(
                5000, "已接管 Win + V", "现在按 Win + V 会打开 MaiCopy。", Forms.ToolTipIcon.Info);
            return;
        }

        // 注册仍失败：回滚注册表，避免系统 Win+V 被白白禁用。
        Log.Warn("重启资源管理器后仍无法注册 Win+V，已回滚注册表");
        ExplorerHotkeys.SetWinVDisabled(false);
        _settings.OverrideWinV = false;
        _settings.Save();
        Forms.MessageBox.Show(
            "仍然无法接管 Win + V，可能被其他程序（安全软件、输入法等）占用。已恢复系统原样。",
            "接管 Win + V",
            Forms.MessageBoxButtons.OK,
            Forms.MessageBoxIcon.Warning);
    }

    private void DisableWinVOverride()
    {
        _messageWindow?.UnregisterWinV();
        _settings.OverrideWinV = false;
        _settings.Save();

        if (!ExplorerHotkeys.IsWinVDisabled())
        {
            _trayIcon?.ShowBalloonTip(4000, "Win + V", "已停止接管，系统剪贴板恢复。", Forms.ToolTipIcon.Info);
            return;
        }

        var confirm = Forms.MessageBox.Show(
            "恢复系统 Win + V 需要重启一次资源管理器（桌面会闪一下，文件夹窗口会关闭）。是否现在恢复？\n\n" +
            "选择“否”也可以：本程序不再拦截，但要等下次重启电脑后系统 Win + V 才会完全恢复。",
            "停止接管 Win + V",
            Forms.MessageBoxButtons.YesNo,
            Forms.MessageBoxIcon.Question,
            Forms.MessageBoxDefaultButton.Button1);

        if (confirm != Forms.DialogResult.Yes)
        {
            return;
        }

        ExplorerHotkeys.SetWinVDisabled(false);
        ExplorerHotkeys.RestartExplorer();
        _trayIcon?.ShowBalloonTip(4000, "Win + V", "已恢复系统剪贴板快捷键。", Forms.ToolTipIcon.Info);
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
                "历史无法保存",
                $"无法写入 {AppPaths.DataDir}，请把程序放到有写权限的目录。",
                Forms.ToolTipIcon.Warning);
        }
    }

    private void ShowPopup()
    {
        if (Dispatcher.HasShutdownStarted)
        {
            return;
        }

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
            if (persist || candidate != preferred)
            {
                _settings.Hotkey = candidate.ToId();
                _settings.Save();
            }

            if (candidate != preferred)
            {
                _trayIcon?.ShowBalloonTip(
                    4000,
                    "快捷键被占用",
                    $"已自动改用 {candidate.ToDisplay()}",
                    Forms.ToolTipIcon.Info);
            }

            return;
        }

        _trayIcon?.ShowBalloonTip(
            6000,
            "快捷键不可用",
            "所有候选快捷键都被其他程序占用，可从托盘菜单查看。",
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

        var openItem = new Forms.ToolStripMenuItem("打开面板");
        openItem.Click += (_, _) => ShowPopup();

        // 快捷键、主题、开机启动、接管 Win+V 全部搬进设置窗口，托盘只留入口。
        var settingsItem = new Forms.ToolStripMenuItem("设置…");
        settingsItem.Click += (_, _) => Dispatcher.BeginInvoke(() => ShowSettings());

        var clearItem = new Forms.ToolStripMenuItem("清空未置顶的历史…");
        clearItem.Click += (_, _) => Dispatcher.BeginInvoke(() => EnsureWindow().RequestClear());

        var exitItem = new Forms.ToolStripMenuItem("退出");
        exitItem.Click += (_, _) =>
        {
            // 接管 Win+V 时，注册表会一直禁用系统快捷键。
            // 退出后程序不在，Win+V 就没有响应了，这里必须提醒，避免用户以为键盘坏了。
            if (_settings.OverrideWinV)
            {
                var result = Forms.MessageBox.Show(
                    "退出后 MaiCopy 不再运行，Win + V 将没有响应（系统自带剪贴板快捷键处于让位状态）。\n\n" +
                    "如果只是暂时不用，建议保持后台运行。确定要退出吗？",
                    "退出 MaiCopy",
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

        _trayMenu = new Forms.ContextMenuStrip();
        _trayMenu.Items.AddRange(new Forms.ToolStripItem[]
        {
            openItem,
            settingsItem,
            new Forms.ToolStripSeparator(),
            clearItem,
            new Forms.ToolStripSeparator(),
            exitItem
        });

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _trayIconImage,
            Text = "MaiCopy · 左键打开面板，右键菜单",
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
