using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OatClipboard.Core;

public sealed class AppSettings
{
    /// <summary>system / light / dark。</summary>
    public string Theme { get; set; } = "system";

    /// <summary>界面语言：zh / en。切换后即时生效，下次启动沿用。</summary>
    public string Language { get; set; } = L10n.Zh;

    public string Hotkey { get; set; } = HotkeyPreset.AltV.ToId();

    /// <summary>
    /// 运行期间接管系统剪贴板快捷键 Win+V。
    /// 系统这个组合不经过 RegisterHotKey，只能靠低级键盘钩子拦截。
    /// </summary>
    public bool OverrideWinV { get; set; } = true;

    /// <summary>历史条数上限。超出后只淘汰最旧的未置顶条目，置顶条目永不淘汰。</summary>
    public int MaxEntries { get; set; } = 1000;

    /// <summary>图片缓存总字节上限。</summary>
    public long MaxBlobBytes { get; set; } = 300L * 1024 * 1024;

    /// <summary>缩略图预览窗口每批加载多少项，点击省略号再加载下一批。</summary>
    public int PreviewBatchSize { get; set; } = 10;

    /// <summary>保留天数，0 表示不按时间清理。超期条目会移入回收站。</summary>
    public int RetentionDays { get; set; }

    /// <summary>回收站保留天数，0 表示不按时间清理。超期条目会从回收站彻底删除。</summary>
    public int TrashRetentionDays { get; set; }

    /// <summary>每次启动把未置顶的历史移入回收站。</summary>
    public bool ClearOnStartup { get; set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsPath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(
                    File.ReadAllText(AppPaths.SettingsPath),
                    JsonOptions.Value);
                if (settings is not null)
                {
                    settings.Normalize();
                    return settings;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("读取设置失败，已使用默认设置", ex);
        }

        var defaults = new AppSettings();
        defaults.Normalize();
        return defaults;
    }

    public void Save()
    {
        try
        {
            AppPaths.EnsureDirectories();
            var temp = AppPaths.SettingsPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions.Value));
            File.Move(temp, AppPaths.SettingsPath, true);
        }
        catch (Exception ex)
        {
            Log.Error("保存设置失败", ex);
        }
    }

    private void Normalize()
    {
        if (Language != L10n.En)
        {
            Language = L10n.Zh;
        }

        if (MaxEntries < 10)
        {
            MaxEntries = 10;
        }

        if (MaxBlobBytes < 16L * 1024 * 1024)
        {
            MaxBlobBytes = 16L * 1024 * 1024;
        }

        if (PreviewBatchSize < 1)
        {
            PreviewBatchSize = 1;
        }
        else if (PreviewBatchSize > 200)
        {
            PreviewBatchSize = 200;
        }

        RetentionDays = Math.Clamp(RetentionDays, 0, 3650);
        TrashRetentionDays = Math.Clamp(TrashRetentionDays, 0, 3650);
    }
}

internal static class JsonOptions
{
    public static readonly JsonSerializerOptions Value = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };
}
