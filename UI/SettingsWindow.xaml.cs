using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

    private readonly DateTime _shownAt = DateTime.UtcNow;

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
        StartupSwitch.IsChecked = app.IsStartupEnabled;
        WinVSwitch.IsChecked = app.Settings.OverrideWinV;
        RetentionBox.Text = app.Settings.RetentionDays.ToString();
        TrashRetentionBox.Text = app.Settings.TrashRetentionDays.ToString();
        ClearOnStartupSwitch.IsChecked = app.Settings.ClearOnStartup;
        _loading = false;

        Loaded += OnLoaded;
    }

    /// <summary>从右侧轻微滑入并淡入，和文本预览、缩略图窗口保持一致。</summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RootShift.X = SlideInOffset;
        Root.Opacity = 0;

        var slide = new DoubleAnimation(SlideInOffset, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        slide.Completed += (_, _) =>
        {
            RootShift.BeginAnimation(TranslateTransform.XProperty, null);
            RootShift.X = 0;
        };

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
        fade.Completed += (_, _) =>
        {
            Root.BeginAnimation(OpacityProperty, null);
            Root.Opacity = 1;
        };

        RootShift.BeginAnimation(TranslateTransform.XProperty, slide);
        Root.BeginAnimation(OpacityProperty, fade);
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

        _closing = true;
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

        CleanupTitle.Text = L10n.T("set.cleanup");
        CleanupHint.Text = L10n.T("set.cleanupHint");
        RetentionLabel.Text = L10n.T("set.retention");
        RetentionUnit.Text = L10n.T("set.days");
        RetentionHint.Text = L10n.T("set.retentionHint");
        RetentionBox.ToolTip = L10n.T("set.retentionHint");
        TrashRetentionLabel.Text = L10n.T("set.trashRetention");
        TrashRetentionUnit.Text = L10n.T("set.days");
        TrashRetentionHint.Text = L10n.T("set.trashRetentionHint");
        TrashRetentionBox.ToolTip = L10n.T("set.trashRetentionTip");

        ClearOnStartupTitle.Text = L10n.T("set.clearOnStartup");
        ClearOnStartupHint.Text = L10n.T("set.clearOnStartupHint");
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
        _app.SetTrashRetentionDays(days);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
