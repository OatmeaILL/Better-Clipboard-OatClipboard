using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 设置窗口：把原先散在托盘菜单里的选项集中到这里。
/// 所有改动即时生效并落盘，控件状态以实际配置为准。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly App _app;

    /// <summary>初始化控件时不要触发事件，否则会把用户设置覆盖掉。</summary>
    private bool _loading;

    /// <summary>弹出系统确认框期间窗口会失活，这时不要顺手把设置窗口关掉。</summary>
    private bool _suppressAutoHide;

    /// <summary>已经在关闭流程中，避免再次 Close 抛"窗口关闭期间无法..."。</summary>
    private bool _closing;

    /// <summary>真正显示出来的时刻。构造函数里要解析一堆模板，那段时间不算。</summary>
    private DateTime _shownAt = DateTime.MaxValue;

    private const double SlideInOffset = 36;

    public SettingsWindow(App app)
    {
        InitializeComponent();
        _app = app;

        _loading = true;
        ApplyLanguage();
        SelectLanguage(app.Settings.Language);
        SelectTheme(ThemeManager.Mode);
        SelectHotkey(app.CurrentHotkey);
        SelectBatch(app.Settings.PreviewBatchSize);
        AutoCollapseSwitch.IsChecked = app.Settings.AutoCollapseDays;
        LowPerfSwitch.IsChecked = app.Settings.LowPerformanceMode;
        StartupSwitch.IsChecked = app.IsStartupEnabled;
        WinVSwitch.IsChecked = app.Settings.OverrideWinV;
        RetentionBox.Text = app.Settings.RetentionDays.ToString();
        RetentionOldestSwitch.IsChecked = app.Settings.RetentionOldestDayOnly;
        TrashRetentionBox.Text = app.Settings.TrashRetentionDays.ToString();
        BlobLimitBox.Text = (app.Settings.MaxBlobBytes / (1024 * 1024)).ToString();
        ClearOnStartupSwitch.IsChecked = app.Settings.ClearOnStartup;
        SearchTitleOnlySwitch.IsChecked = app.Settings.SearchTitleOnly;
        ExcludedBox.Text = string.Join(", ", app.Settings.ExcludedProcesses);
        _loading = false;

        GeneralNav.IsChecked = true;

        Loaded += OnLoaded;
    }

    /// <summary>左侧分类切换：只显示对应的一组设置，避免所有项堆成一条长列表。</summary>
    private void Page_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag })
        {
            return;
        }

        GeneralPage.Visibility = tag == "general" ? Visibility.Visible : Visibility.Collapsed;
        ShortcutsPage.Visibility = tag == "shortcuts" ? Visibility.Visible : Visibility.Collapsed;
        DisplayPage.Visibility = tag == "display" ? Visibility.Visible : Visibility.Collapsed;
        StoragePage.Visibility = tag == "storage" ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>从右侧轻微滑入并淡入，和文本预览、缩略图窗口保持一致。</summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _shownAt = DateTime.UtcNow;

        if (PerformanceMode.Enabled || !AnimationHelper.AnimationsEnabled)
        {
            RootShift.X = 0;
            Opacity = 1;
            return;
        }

        // 淡入必须走窗口整体不透明度：底色和系统阴影是画在窗口上的，
        // 只让内容淡入会先弹出一个空窗口、再装进内容，看着很割裂。
        RootShift.X = SlideInOffset;
        Opacity = 0;

        var slide = new DoubleAnimation(SlideInOffset, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        slide.Smooth();
        slide.Completed += (_, _) =>
        {
            RootShift.BeginAnimation(TranslateTransform.XProperty, null);
            RootShift.X = 0;
        };

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
        fade.Smooth();
        fade.Completed += (_, _) =>
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
        };

        RootShift.BeginAnimation(TranslateTransform.XProperty, slide);
        BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>非置顶时，点击窗口外（窗口失活）自动退场；置顶或弹模态框时不关。</summary>
    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (Topmost || _suppressAutoHide || _closing)
        {
            return;
        }

        // 刚显示的瞬间可能因为主面板让位而短暂失活。这时既不该关（会"一闪就没"），
        // 也不能同步 Close（Show/Close 重叠会抛"在窗口关闭期间无法..."）。留个 200ms 缓冲。
        if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 200)
        {
            return;
        }

        RequestClose();
    }

    /// <summary>
    /// 所有关闭入口（失焦、关闭按钮、Esc）统一走这里。
    /// 关闭按钮和 Esc 以前直接调 Close()，窗口关闭过程中会再触发一次失焦，
    /// 于是又排了一次 Close()——就是日志里那个"窗口关闭期间无法 Close"。
    /// </summary>
    private void RequestClose()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;

        // 推到消息循环末尾再关，避免和正在进行的 Show/Activate 过渡重叠。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsVisible)
            {
                Close();
            }
        }));
    }

    /// <summary>按当前语言重新设置窗口里所有静态文案。</summary>
    private void ApplyLanguage()
    {
        Title = L10n.T("window.settings");
        HeaderText.Text = L10n.T("set.title");
        CloseButton.ToolTip = L10n.T("tip.close");

        GeneralNav.Content = L10n.T("set.nav.general");
        ShortcutsNav.Content = L10n.T("set.nav.shortcuts");
        DisplayNav.Content = L10n.T("set.nav.display");
        StorageNav.Content = L10n.T("set.nav.storage");

        LanguageTitle.Text = L10n.T("set.language");
        LanguageHint.Text = L10n.T("set.languageHint");
        LanguageZh.Content = L10n.T("set.langZh");
        LanguageEn.Content = L10n.T("set.langEn");

        ThemeTitle.Text = L10n.T("set.theme");
        ThemeHint.Text = L10n.T("set.themeHint");
        ThemeSystem.Content = L10n.T("set.themeSystem");
        ThemeLight.Content = L10n.T("set.themeLight");
        ThemeDark.Content = L10n.T("set.themeDark");

        HotkeyTitle.Text = L10n.T("set.hotkey");
        HotkeyHint.Text = L10n.T("set.hotkeyHint");

        StartupTitle.Text = L10n.T("set.startup");
        StartupHint.Text = L10n.T("set.startupHint");

        WinVTitle.Text = L10n.T("set.winv");
        WinVHint.Text = L10n.T("set.winvHint");

        BatchTitle.Text = L10n.T("set.batch");
        BatchHint.Text = L10n.T("set.batchHint");

        AutoCollapseTitle.Text = L10n.T("set.autoCollapse");
        AutoCollapseHint.Text = L10n.T("set.autoCollapseHint");

        SearchTitleOnlyTitle.Text = L10n.T("set.searchTitleOnly");
        SearchTitleOnlyHint.Text = L10n.T("set.searchTitleOnlyHint");

        LowPerfTitle.Text = L10n.T("set.lowPerf");
        LowPerfHint.Text = L10n.T("set.lowPerfHint");

        ExcludedTitle.Text = L10n.T("set.excluded");
        ExcludedHint.Text = L10n.T("set.excludedHint");
        ExcludedBox.ToolTip = L10n.T("set.excludedTip");

        CleanupTitle.Text = L10n.T("set.cleanup");
        CleanupHint.Text = L10n.T("set.cleanupHint");
        RetentionLabel.Text = L10n.T("set.retention");
        RetentionUnit.Text = L10n.T("set.days");
        RetentionHint.Text = L10n.T("set.retentionHint");
        RetentionBox.ToolTip = L10n.T("set.retentionHint");
        RetentionOldestTitle.Text = L10n.T("set.retentionOldest");
        RetentionOldestHint.Text = L10n.T("set.retentionOldestHint");
        TrashRetentionLabel.Text = L10n.T("set.trashRetention");
        TrashRetentionUnit.Text = L10n.T("set.days");
        TrashRetentionHint.Text = L10n.T("set.trashRetentionHint");
        TrashRetentionBox.ToolTip = L10n.T("set.trashRetentionTip");
        BlobLimitTitle.Text = L10n.T("set.blobLimit");
        BlobLimitHint.Text = L10n.T("set.blobLimitHint");
        BlobLimitUnit.Text = L10n.T("set.blobLimitUnit");

        ClearOnStartupTitle.Text = L10n.T("set.clearOnStartup");
        ClearOnStartupHint.Text = L10n.T("set.clearOnStartupHint");

        TransferTitle.Text = L10n.T("set.transfer");
        TransferHint.Text = L10n.T("set.transferHint");
        ExportButton.Content = L10n.T("set.export");
        ImportButton.Content = L10n.T("set.import");

        if (TransferStatus.Visibility == Visibility.Visible)
        {
            TransferStatus.Text = string.Empty;
            TransferStatus.Visibility = Visibility.Collapsed;
        }
    }

    private void SelectLanguage(string language)
    {
        var target = language == L10n.En ? LanguageEn : LanguageZh;
        target.IsChecked = true;
    }

    private void SelectTheme(AppThemeMode mode)
    {
        var target = mode switch
        {
            AppThemeMode.Light => ThemeLight,
            AppThemeMode.Dark => ThemeDark,
            _ => ThemeSystem
        };

        target.IsChecked = true;
    }

    private void SelectHotkey(HotkeyPreset preset)
    {
        var target = preset switch
        {
            HotkeyPreset.CtrlShiftV => HotkeyCtrlShiftV,
            HotkeyPreset.CtrlAltV => HotkeyCtrlAltV,
            HotkeyPreset.WinShiftV => HotkeyWinShiftV,
            _ => HotkeyAltV
        };

        target.IsChecked = true;
    }

    private void SelectBatch(int size)
    {
        var target = size switch
        {
            <= 5 => Batch5,
            <= 10 => Batch10,
            <= 20 => Batch20,
            _ => Batch50
        };

        target.IsChecked = true;
    }

    private void Language_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag })
        {
            return;
        }

        _app.SetLanguage(tag);

        // 语言变了，本窗口自己也要重排一遍文案；主面板与托盘由 App 负责刷新。
        ApplyLanguage();
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag })
        {
            return;
        }

        _app.SetTheme(ThemeManager.Parse(tag));
    }

    private void Hotkey_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag })
        {
            return;
        }

        _app.ApplyHotkey(HotkeyPresets.FromId(tag), true);

        // 注册失败时 App 会自动换用别的组合，这里把控件拉回实际生效的那个。
        _loading = true;
        SelectHotkey(_app.CurrentHotkey);
        _loading = false;
    }

    private void Startup_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _app.SetStartup(StartupSwitch.IsChecked == true);

        _loading = true;
        StartupSwitch.IsChecked = _app.IsStartupEnabled;
        _loading = false;
    }

    private void WinV_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        // 切换接管会弹系统确认框，期间本窗口会失活，别让交接行为把它关掉。
        _suppressAutoHide = true;
        try
        {
            _app.SetOverrideWinV(WinVSwitch.IsChecked == true);
        }
        finally
        {
            _suppressAutoHide = false;
        }

        // 用户可能在中途取消确认，以实际结果为准。
        _loading = true;
        WinVSwitch.IsChecked = _app.Settings.OverrideWinV;
        _loading = false;
    }

    private void Batch_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var size))
        {
            return;
        }

        _app.SetPreviewBatchSize(size);
    }

    private void AutoCollapse_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _app.SetAutoCollapseDays(AutoCollapseSwitch.IsChecked == true);
    }

    private void SearchTitleOnly_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _app.SetSearchTitleOnly(SearchTitleOnlySwitch.IsChecked == true);
    }

    /// <summary>排除的应用：逗号 / 分号 / 换行分隔，失焦或回车时保存并回填规范化后的文本。</summary>
    private void Excluded_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        ApplyExcludedProcesses();
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    private void Excluded_LostFocus(object sender, RoutedEventArgs e) => ApplyExcludedProcesses();

    private void ApplyExcludedProcesses()
    {
        if (_loading)
        {
            return;
        }

        var names = ExcludedBox.Text.Split(
                new[] { ',', '，', ';', '；', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(AppSettings.NormalizeProcessName)
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .ToList();

        // 失焦 / 关窗也会触发这里，内容没变就不要重复落盘写日志。
        if (!names.SequenceEqual(_app.Settings.ExcludedProcesses, StringComparer.OrdinalIgnoreCase))
        {
            _app.SetExcludedProcesses(names);
        }

        ExcludedBox.Text = string.Join(", ", _app.Settings.ExcludedProcesses);
    }

    private void ShowTransferStatus(string message)
    {
        TransferStatus.Text = message;
        TransferStatus.Visibility = Visibility.Visible;
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = L10n.T("set.export"),
            Filter = L10n.T("dialog.zipFilter"),
            DefaultExt = ".zip",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"OatClipboard-history-{DateTime.Now:yyyyMMdd-HHmmss}.zip"
        };

        _suppressAutoHide = true;
        bool? result;
        try
        {
            result = dialog.ShowDialog(this);
        }
        finally
        {
            _suppressAutoHide = false;
        }

        if (result != true)
        {
            return;
        }

        ShowTransferStatus(L10n.T("set.transferWorking"));
        var (ok, message) = await _app.ExportHistoryAsync(dialog.FileName);
        if (_closing)
        {
            return;
        }

        ShowTransferStatus(message);
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = L10n.T("set.import"),
            Filter = L10n.T("dialog.zipFilter"),
            CheckFileExists = true,
            Multiselect = false
        };

        _suppressAutoHide = true;
        bool? result;
        try
        {
            result = dialog.ShowDialog(this);
        }
        finally
        {
            _suppressAutoHide = false;
        }

        if (result != true)
        {
            return;
        }

        ShowTransferStatus(L10n.T("set.transferWorking"));
        var (ok, added, skipped) = await _app.ImportHistoryAsync(dialog.FileName);
        if (_closing)
        {
            return;
        }

        if (!ok)
        {
            ShowTransferStatus(L10n.T("toast.importFailed"));
            return;
        }

        ShowTransferStatus(L10n.F("toast.imported", added, skipped));
    }

    private void LowPerf_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _app.SetLowPerformanceMode(LowPerfSwitch.IsChecked == true);
    }

    /// <summary>保留天数只允许数字，避免输入中文/符号后再去转换。</summary>
    private void Retention_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e) =>
        e.Handled = !e.Text.All(char.IsDigit);

    private void Retention_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
        {
            return;
        }

        ApplyRetention();
        System.Windows.Input.Keyboard.ClearFocus();
        e.Handled = true;
    }

    private void Retention_LostFocus(object sender, RoutedEventArgs e) => ApplyRetention();

    private void ApplyRetention()
    {
        if (_loading)
        {
            return;
        }

        if (!int.TryParse(RetentionBox.Text, out var days))
        {
            days = _app.Settings.RetentionDays;
        }

        days = Math.Clamp(days, 0, 3650);
        RetentionBox.Text = days.ToString();
        if (days == _app.Settings.RetentionDays)
        {
            // Enter 后再失焦会再进来一次；没变就不重复写设置和扫描历史。
            return;
        }

        _app.SetRetentionDays(days);
    }

    private void ClearOnStartup_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _app.SetClearOnStartup(ClearOnStartupSwitch.IsChecked == true);
    }

    private void TrashRetention_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
        {
            return;
        }

        ApplyTrashRetention();
        System.Windows.Input.Keyboard.ClearFocus();
        e.Handled = true;
    }

    private void TrashRetention_LostFocus(object sender, RoutedEventArgs e) => ApplyTrashRetention();

    private void ApplyTrashRetention()
    {
        if (_loading)
        {
            return;
        }

        if (!int.TryParse(TrashRetentionBox.Text, out var days))
        {
            days = _app.Settings.TrashRetentionDays;
        }

        days = Math.Clamp(days, 0, 3650);
        TrashRetentionBox.Text = days.ToString();
        if (days == _app.Settings.TrashRetentionDays)
        {
            return;
        }

        _app.SetTrashRetentionDays(days);
    }

    private void RetentionOldest_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _app.SetRetentionOldestDayOnly(RetentionOldestSwitch.IsChecked == true);
    }

    private void BlobLimit_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        ApplyBlobLimit();
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    private void BlobLimit_LostFocus(object sender, RoutedEventArgs e) => ApplyBlobLimit();

    private void ApplyBlobLimit()
    {
        if (_loading)
        {
            return;
        }

        if (!int.TryParse(BlobLimitBox.Text, out var megabytes))
        {
            megabytes = (int)(_app.Settings.MaxBlobBytes / (1024 * 1024));
        }

        megabytes = Math.Clamp(megabytes, 16, 10240);
        BlobLimitBox.Text = megabytes.ToString();
        if ((long)megabytes * 1024 * 1024 == _app.Settings.MaxBlobBytes)
        {
            return;
        }

        _app.SetBlobLimitMB(megabytes);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => RequestClose();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            RequestClose();
            e.Handled = true;
        }
    }
}
