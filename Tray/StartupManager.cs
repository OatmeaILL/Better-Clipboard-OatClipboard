using System.IO;
using Microsoft.Win32;
using OatClipboard.Core;

namespace OatClipboard.Tray;

/// <summary>
/// 开机启动只写当前用户的 Run 键，不碰系统级配置。
/// 只有确认当前进程就是 OatClipboard.exe 时才允许开启，避免把 dotnet 宿主路径写进启动项。
/// </summary>
internal static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "OatClipboard";

    private static string? ExecutablePath
    {
        get
        {
            var path = Environment.ProcessPath;
            if (string.IsNullOrEmpty(path) ||
                !Path.GetFileName(path).Equals("OatClipboard.exe", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return path;
        }
    }

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
                if (key?.GetValue(ValueName) is not string value || string.IsNullOrWhiteSpace(value))
                {
                    return false;
                }

                var target = value.Trim().Trim('"');
                return string.Equals(target, ExecutablePath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        var executable = ExecutablePath;
        if (executable is null)
        {
            Log.Warn("当前不是以 OatClipboard.exe 方式运行，拒绝修改开机启动");
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
            if (key is null)
            {
                return false;
            }

            if (enabled)
            {
                key.SetValue(ValueName, "\"" + executable + "\"");
            }
            else
            {
                key.DeleteValue(ValueName, false);
            }

            Log.Info(enabled ? "已开启开机启动" : "已关闭开机启动");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("修改开机启动失败", ex);
            return false;
        }
    }
}
