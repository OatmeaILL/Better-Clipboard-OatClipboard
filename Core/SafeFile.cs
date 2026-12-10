using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;

namespace OatClipboard.Core;

/// <summary>
/// 本程序唯一允许触碰文件的地方。约束有三条：
/// 1. 只删除 data/blobs、data/thumbs 里由本程序生成、且文件名符合固定规则的缓存；
/// 2. 绝不删除、移动、重命名用户的任何文件；
/// 3. 对外写文件只发生在用户通过“另存为”对话框亲自选定路径时。
/// </summary>
internal static class SafeFile
{
    /// <summary>缓存文件名只允许 32 位十六进制 id 加 .png，杜绝任意路径拼接。</summary>
    private static readonly Regex OwnedName =
        new(@"^[0-9a-f]{32}\.png$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool TryResolveOwned(string directory, string? name, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrEmpty(name) || !OwnedName.IsMatch(name))
        {
            return false;
        }

        try
        {
            var root = Path.GetFullPath(directory);
            var candidate = Path.GetFullPath(Path.Combine(root, name));
            if (!candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            fullPath = candidate;
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"解析缓存路径失败：{name}", ex);
            return false;
        }
    }

    public static string ResolveOwned(string directory, string name) =>
        TryResolveOwned(directory, name, out var full)
            ? full
            : throw new InvalidOperationException($"非法的缓存文件名：{name}");

    /// <summary>删除本程序自己的缓存文件。名字不合规则时直接拒绝，不做任何删除。</summary>
    public static bool DeleteOwned(string directory, string? name)
    {
        if (!TryResolveOwned(directory, name, out var full))
        {
            return false;
        }

        try
        {
            if (!File.Exists(full))
            {
                return false;
            }

            File.Delete(full);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"删除缓存文件失败：{name}", ex);
            return false;
        }
    }

    /// <summary>把缓存里的图片另存到用户自己选择的位置。</summary>
    public static bool SavePngWithDialog(Window? owner, string blobFullPath, string suggestedName)
    {
        try
        {
            if (!File.Exists(blobFullPath))
            {
                return false;
            }

            var dialog = new SaveFileDialog
            {
                Title = L10n.T("dialog.saveAs"),
                Filter = L10n.T("dialog.pngFilter"),
                DefaultExt = ".png",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = suggestedName
            };

            var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (result != true)
            {
                return false;
            }

            var target = dialog.FileName;
            if (!target.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                target += ".png";
            }

            File.Copy(blobFullPath, target, true);
            Log.Info($"图片已另存为：{target}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("另存图片失败", ex);
            return false;
        }
    }

    /// <summary>让用户亲自选定一个目标文件夹；取消时返回 false。</summary>
    public static bool TryPickFolder(Window? owner, out string folder)
    {
        folder = string.Empty;
        var dialog = new OpenFolderDialog
        {
            Title = L10n.T("dialog.pickFolder"),
            Multiselect = false
        };

        var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        if (result != true)
        {
            return false;
        }

        folder = dialog.FolderName;
        return !string.IsNullOrEmpty(folder);
    }

    /// <summary>
    /// 把一组源文件复制到目标文件夹。只复制、不移动，
    /// 同名文件自动改名，绝不覆盖目标位置已有的任何文件。可在后台线程调用。
    /// </summary>
    public static (int Copied, int Failed) CopyFiles(string targetDirectory, IReadOnlyList<string> sources)
    {
        var copied = 0;
        var failed = 0;

        foreach (var source in sources)
        {
            try
            {
                var name = Path.GetFileName(source);
                if (string.IsNullOrEmpty(name))
                {
                    failed++;
                    Log.Warn($"另存文件跳过：源路径没有文件名 | {source}");
                    continue;
                }

                var target = MakeUniquePath(targetDirectory, name);
                File.Copy(source, target, false);
                copied++;
            }
            catch (Exception ex)
            {
                failed++;
                Log.Error($"另存文件失败：{source}", ex);
            }
        }

        Log.Info($"文件另存完成：成功 {copied} 项，失败 {failed} 项，目标 {targetDirectory}");
        return (copied, failed);
    }

    /// <summary>目标已存在时追加 (1)、(2)… 后缀，绝不覆盖。</summary>
    private static string MakeUniquePath(string directory, string fileName)
    {
        var target = Path.Combine(directory, fileName);
        if (!File.Exists(target))
        {
            return target;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var index = 1; index < 1000; index++)
        {
            target = Path.Combine(directory, $"{stem} ({index}){extension}");
            if (!File.Exists(target))
            {
                return target;
            }
        }

        throw new IOException("目标文件夹里同名文件过多");
    }

    /// <summary>只在资源管理器里定位文件，不打开、不执行它。</summary>
    public static bool RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                return true;
            }

            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Error("打开资源管理器失败", ex);
        }

        return false;
    }
}
