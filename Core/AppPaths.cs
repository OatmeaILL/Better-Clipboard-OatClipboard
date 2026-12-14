using System.IO;

namespace OatClipboard.Core;

/// <summary>
/// 全部数据都放在程序运行目录下，不写入系统盘，也不依赖 %APPDATA%。
/// </summary>
internal static class AppPaths
{
    public static string BaseDir { get; } = AppContext.BaseDirectory;

    public static string DataDir { get; } = Path.Combine(BaseDir, "data");

    public static string IndexPath { get; } = Path.Combine(DataDir, "index.json");

    /// <summary>正式的索引是 gzip 压缩的，旧版本留下的明文 index.json 会在载入后自动迁移。</summary>
    public static string CompressedIndexPath { get; } = IndexPath + ".gz";

    public static string SettingsPath { get; } = Path.Combine(DataDir, "settings.json");

    public static string LogPath { get; } = Path.Combine(DataDir, "log.txt");

    /// <summary>图片原图缓存，仅存放本程序自己生成的 PNG。</summary>
    public static string BlobsDir { get; } = Path.Combine(DataDir, "blobs");

    /// <summary>图片缩略图缓存，文件名与原图一致。</summary>
    public static string ThumbsDir { get; } = Path.Combine(DataDir, "thumbs");

    /// <summary>拖放位图时导出的临时 PNG，放程序目录，不写系统临时目录（C 盘）。</summary>
    public static string DragDir { get; } = Path.Combine(DataDir, "drag");

    /// <summary>历史索引的每日自动备份。</summary>
    public static string BackupDir { get; } = Path.Combine(DataDir, "backups");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(BlobsDir);
        Directory.CreateDirectory(ThumbsDir);
    }
}
