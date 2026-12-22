using System.Diagnostics;
using Microsoft.Win32;

namespace OatClipboard.Core;

/// <summary>
/// Win+字母 这类系统快捷键归资源管理器管，普通 RegisterHotKey 会被占用（错误 1409）。
/// Explorer 提供了一个官方开关 DisabledHotkeys，把指定字母从系统手里释放出来；
/// 写入后需要重启一次资源管理器才会生效。
///
/// 这里只读写当前用户（HKCU）的设置，不碰任何文件，也不碰系统级配置。
/// </summary>
internal static class ExplorerHotkeys
{
    private const string AdvancedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string DisabledHotkeysValue = "DisabledHotkeys";

    /// <summary>资源管理器当前是否已经释放了 Win+V。</summary>
    public static bool IsWinVDisabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AdvancedKeyPath);
            var value = key?.GetValue(DisabledHotkeysValue) as string;
            return !string.IsNullOrWhiteSpace(value) &&
                   Split(value).Any(item => item.Equals("V", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            Log.Warn($"读取 DisabledHotkeys 失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>添加或移除 V，保留用户已有其它禁用项。</summary>
    public static bool SetWinVDisabled(bool disabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(AdvancedKeyPath, true);
            if (key is null)
            {
                return false;
            }

            var current = key.GetValue(DisabledHotkeysValue) as string ?? string.Empty;
            var items = Split(current).ToList();
            var has = items.Any(item => item.Equals("V", StringComparison.OrdinalIgnoreCase));

            if (disabled == has)
            {
                return true;
            }

            if (disabled)
            {
                items.Add("V");
            }
            else
            {
                items.RemoveAll(item => item.Equals("V", StringComparison.OrdinalIgnoreCase));
            }

            if (items.Count == 0)
            {
                key.DeleteValue(DisabledHotkeysValue, false);
            }
            else
            {
                key.SetValue(DisabledHotkeysValue, string.Join(",", items), RegistryValueKind.String);
            }

            Log.Info(disabled ? "已禁用资源管理器的 Win+V" : "已恢复资源管理器的 Win+V");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("修改资源管理器快捷键设置失败", ex);
            return false;
        }
    }

    /// <summary>
    /// 重启资源管理器让注册表设置生效。会关闭已打开的文件夹窗口，调用前必须征得用户同意。
    /// 异步执行，等待期间不冻结设置窗口。
    /// </summary>
    public static async Task RestartExplorerAsync()
    {
        try
        {
            var kill = Process.Start(new ProcessStartInfo("taskkill", "/f /im explorer.exe")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });

            if (kill is not null)
            {
                using var timeout = new CancellationTokenSource(3000);
                try
                {
                    await kill.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    // 超时后继续启动 explorer，下面的补启逻辑会兜底。
                }
            }

            await Task.Delay(600);

            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
            await Task.Delay(1500);

            // 保险：万一没起来，再补一次，避免用户桌面空白。
            if (Process.GetProcessesByName("explorer").Length == 0)
            {
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                Log.Warn("资源管理器首次重启未成功，已重试");
            }

            Log.Info("资源管理器已重启");
        }
        catch (Exception ex)
        {
            Log.Error("重启资源管理器失败", ex);
        }
    }

    private static IEnumerable<string> Split(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
