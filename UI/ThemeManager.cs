using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace OatClipboard.UI;

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

/// <summary>
/// 浅色/深色两套配色，跟随系统时监听系统主题变化。
/// 颜色统一写在这里，XAML 只引用资源键。
/// </summary>
internal static class ThemeManager
{
    public static AppThemeMode Mode { get; private set; } = AppThemeMode.System;

    public static bool IsDark { get; private set; }

    public static void Initialize(AppThemeMode mode)
    {
        Mode = mode;
        ApplyCurrent();

        SystemEvents.UserPreferenceChanged += (_, args) =>
        {
            if (args.Category != UserPreferenceCategory.General || Mode != AppThemeMode.System)
            {
                return;
            }

            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    ApplyCurrent();
                }
                catch
                {
                    // 程序可能正在退出。
                }
            });
        };
    }

    public static void SetMode(AppThemeMode mode)
    {
        Mode = mode;
        ApplyCurrent();
    }

    public static AppThemeMode Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "light" => AppThemeMode.Light,
        "dark" => AppThemeMode.Dark,
        _ => AppThemeMode.System
    };

    public static string ToId(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => "light",
        AppThemeMode.Dark => "dark",
        _ => "system"
    };

    private static void ApplyCurrent() =>
        Apply(Mode == AppThemeMode.System ? IsSystemDark() : Mode == AppThemeMode.Dark);

    private static void Apply(bool dark)
    {
        IsDark = dark;
        var resources = Application.Current.Resources;

        if (dark)
        {
            Set(resources, "WindowBgBrush", 0x1E, 0x1E, 0x1E);
            Set(resources, "CardBrush", 0x2A, 0x2A, 0x2A);
            Set(resources, "CardHoverBrush", 0x33, 0x33, 0x33);
            Set(resources, "CardSelectedBrush", 0x3A, 0x3A, 0x3A);
            Set(resources, "HoverBrush", 0x38, 0x38, 0x38);
            Set(resources, "PressedBrush", 0x42, 0x42, 0x42);
            Set(resources, "InputBgBrush", 0x2A, 0x2A, 0x2A);
            Set(resources, "ThumbBgBrush", 0x38, 0x38, 0x38);
            Set(resources, "MenuBgBrush", 0x2B, 0x2B, 0x2B);
            Set(resources, "PanelBorderBrush", 0xFF, 0xFF, 0xFF, 0x26);
            Set(resources, "DividerBrush", 0xFF, 0xFF, 0xFF, 0x1F);
            Set(resources, "TextPrimaryBrush", 0xFF, 0xFF, 0xFF);
            Set(resources, "TextSecondaryBrush", 0xB4, 0xB4, 0xB4);
            Set(resources, "TextTertiaryBrush", 0x8A, 0x8A, 0x8A);
            Set(resources, "AccentBrush", 0x60, 0xCD, 0xFF);
            Set(resources, "AccentSoftBrush", 0x60, 0xCD, 0xFF, 0x22);
            Set(resources, "DangerBrush", 0xFF, 0x99, 0xA4);
            Set(resources, "ScrollThumbBrush", 0x5A, 0x5A, 0x5A);
            Set(resources, "ScrollThumbHoverBrush", 0x7A, 0x7A, 0x7A);
            Set(resources, "OverlayBrush", 0x00, 0x00, 0x00, 0x99);
            Set(resources, "OnAccentBrush", 0x15, 0x15, 0x15);
            resources["ShadowOpacity"] = 0.45;
        }
        else
        {
            Set(resources, "WindowBgBrush", 0xF5, 0xF5, 0xF5);
            Set(resources, "CardBrush", 0xFF, 0xFF, 0xFF);
            Set(resources, "CardHoverBrush", 0xF3, 0xF3, 0xF3);
            Set(resources, "CardSelectedBrush", 0xE6, 0xEF, 0xFA);
            Set(resources, "HoverBrush", 0xE9, 0xE9, 0xE9);
            Set(resources, "PressedBrush", 0xDD, 0xDD, 0xDD);
            Set(resources, "InputBgBrush", 0xFF, 0xFF, 0xFF);
            Set(resources, "ThumbBgBrush", 0xEC, 0xEC, 0xEC);
            Set(resources, "MenuBgBrush", 0xFF, 0xFF, 0xFF);
            Set(resources, "PanelBorderBrush", 0x00, 0x00, 0x00, 0x1A);
            Set(resources, "DividerBrush", 0x00, 0x00, 0x00, 0x14);
            Set(resources, "TextPrimaryBrush", 0x1A, 0x1A, 0x1A);
            Set(resources, "TextSecondaryBrush", 0x5F, 0x5F, 0x5F);
            Set(resources, "TextTertiaryBrush", 0x8A, 0x8A, 0x8A);
            Set(resources, "AccentBrush", 0x00, 0x67, 0xC0);
            Set(resources, "AccentSoftBrush", 0x00, 0x67, 0xC0, 0x1A);
            Set(resources, "DangerBrush", 0xC4, 0x2B, 0x1C);
            Set(resources, "ScrollThumbBrush", 0xC8, 0xC8, 0xC8);
            Set(resources, "ScrollThumbHoverBrush", 0xA6, 0xA6, 0xA6);
            Set(resources, "OverlayBrush", 0x00, 0x00, 0x00, 0x66);
            Set(resources, "OnAccentBrush", 0xFF, 0xFF, 0xFF);
            resources["ShadowOpacity"] = 0.18;
        }
    }

    private static void Set(ResourceDictionary resources, string key, byte r, byte g, byte b) =>
        resources[key] = new SolidColorBrush(Color.FromRgb(r, g, b));

    private static void Set(ResourceDictionary resources, string key, byte r, byte g, byte b, byte alpha) =>
        resources[key] = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }
}
