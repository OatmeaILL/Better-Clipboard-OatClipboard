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
    /// 先尝试直接 RegisterHotKey；被资源管理器占用时经 Explorer 的 DisabledHotkeys
    /// 释放（需重启资源管理器）后再注册，失败会回滚。
    /// </summary>
    public bool OverrideWinV { get; set; } = true;

    /// <summary>历史条数上限。超出后只淘汰最旧的未置顶条目，置顶条目永不淘汰。</summary>
    public int MaxEntries { get; set; } = 1000;

    /// <summary>图片缓存总字节上限。</summary>
    public long MaxBlobBytes { get; set; } = 300L * 1024 * 1024;

    /// <summary>缩略图预览窗口每批加载多少项，点击省略号再加载下一批。</summary>
    public int PreviewBatchSize { get; set; } = 10;

    /// <summary>
    /// 把今天以前的条目按日期折叠成一行标题，只有点开才加载。关闭后恢复成一条到底的列表。
    /// </summary>
    public bool AutoCollapseDays { get; set; } = true;

    /// <summary>
    /// 低性能模式：关闭平滑滚动与进出场动画，滚动期间不加载缩略图。
    /// 给低配机器或远程桌面用，默认关闭。
    /// </summary>
    public bool LowPerformanceMode { get; set; }

    /// <summary>
    /// 用户点过的日期展开状态（键是 yyyy-MM-dd）。界面只记录最近 60 天，配置最多保留 90 条；
    /// 重启后仍保持"哪几天是展开的"，而不是每次只留今天。
    /// </summary>
    public Dictionary<string, bool> DayStates { get; set; } = new();

    /// <summary>
    /// 不记录剪贴板的来源应用进程名（不含 .exe，大小写不敏感）。
    /// </summary>
    public List<string> ExcludedProcesses { get; set; } = new();

    /// <summary>
    /// 搜索时只匹配标题 / 副标题 / 文件名，不扫描正文，适合历史里长文本很多时使用。
    /// </summary>
    public bool SearchTitleOnly { get; set; }

    /// <summary>保留天数，0 表示不按时间清理。超期条目会移入回收站。</summary>
    public int RetentionDays { get; set; }

    /// <summary>回收站保留天数，0 表示不按时间清理。超期条目会从回收站彻底删除。</summary>
    public int TrashRetentionDays { get; set; }

    /// <summary>
    /// 按保留天数清理时每次只处理最早一天的过期记录，而不是把所有超期条目一次清掉。
    /// 关闭时保持原行为：一次清理全部超期条目。
    /// </summary>
    public bool RetentionOldestDayOnly { get; set; }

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

        // 手改过的配置文件可能把 DayStates / ExcludedProcesses 写成 null，后续访问会直接抛空引用。
        DayStates ??= new();
        ExcludedProcesses ??= new();

        // 进程名去空、去重、去掉 .exe 后缀，最多保留 100 个，避免配置无限膨胀。
        ExcludedProcesses = ExcludedProcesses
            .Select(name => NormalizeProcessName(name))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .ToList();

        // 配置可能被手改过，折叠状态最多留 90 条，避免无限增长。
        if (DayStates.Count > 90)
        {
            DayStates = DayStates
                .OrderByDescending(pair => pair.Key, StringComparer.Ordinal)
                .Take(90)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
        }
    }

    /// <summary>进程名规范化：去空白、去 .exe 后缀。CaptureService 与设置窗口共用。</summary>
    public static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var trimmed = name.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed;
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
