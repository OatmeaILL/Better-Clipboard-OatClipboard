using System.IO;

namespace OatClipboard.Core;

/// <summary>
/// 轻量操作日志：只记录关键动作与失败原因，便于事后排查。
/// 任何写入失败都不允许影响主流程。
/// </summary>
internal static class Log
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? exception = null)
    {
        Write("ERROR", exception is null ? message : $"{message} | {exception.GetType().Name}: {exception.Message}");
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                AppPaths.EnsureDirectories();
                Rotate();
                File.AppendAllText(
                    AppPaths.LogPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // 日志不可用时保持静默，避免因日志把主流程带崩。
        }
    }

    private static void Rotate()
    {
        var info = new FileInfo(AppPaths.LogPath);
        if (!info.Exists || info.Length < MaxBytes)
        {
            return;
        }

        var archive = AppPaths.LogPath + ".1";
        File.Move(AppPaths.LogPath, archive, true);
    }
}
