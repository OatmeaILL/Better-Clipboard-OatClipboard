using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaiCopy.Core;

namespace MaiCopy.UI;

/// <summary>
/// 设置窗口：把原先散在托盘菜单里的选项集中到这里。
/// 所有改动即时生效并落盘，控件状态以实际配置为准。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly App _app;

    /// <summary>初始化控件时不要触发事件，否则会把用户设置覆盖掉。</summary>
    private bool _loading;

    public SettingsWindow(App app)
    {
        InitializeComponent();
        _app = app;

        _loading = true;
        SelectTheme(ThemeManager.Mode);
        SelectHotkey(app.CurrentHotkey);
        SelectBatch(app.Settings.PreviewBatchSize);
        StartupSwitch.IsChecked = app.IsStartupEnabled;
        WinVSwitch.IsChecked = app.Settings.OverrideWinV;
        RetentionBox.Text = app.Settings.RetentionDays.ToString();
        TrashRetentionBox.Text = app.Settings.TrashRetentionDays.ToString();
        ClearOnStartupSwitch.IsChecked = app.Settings.ClearOnStartup;
        _loading = false;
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

        _app.SetOverrideWinV(WinVSwitch.IsChecked == true);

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
