using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace OatClipboard.Core;

/// <summary>
/// 把历史条目写回剪切板。只写剪切板，不模拟按键、不自动粘贴，
/// 用户按自己的方式粘贴即可，避免往别的程序里注入输入。
/// </summary>
internal static class ClipboardWriter
{
    private const string PngFormat = "PNG";
    private const string PreferredDropEffectFormat = "Preferred DropEffect";

    /// <summary>DROPEFFECT_COPY：粘贴方只会复制文件，不会移动。</summary>
    private const int DropEffectCopy = 1;

    public static bool Put(ClipboardEntry entry, out string message) => PutCore(entry, false, out message);

    public static bool PutPlainText(ClipboardEntry entry, out string message) => PutCore(entry, true, out message);

    /// <summary>
    /// 写回剪贴板的异步版本。图片条目把读盘与 PNG 解码放到后台线程，
    /// 界面线程只负责最后的 SetDataObject，避免点击粘贴时卡主线程。
    /// 必须在 UI 线程调用。
    /// </summary>
    public static async Task<(bool Ok, string Message)> PutAsync(ClipboardEntry entry, bool plainOnly = false)
    {
        if (entry.Kind != EntryKind.Image || plainOnly)
        {
            return (PutCore(entry, plainOnly, out var syncMessage), syncMessage);
        }

        if (entry.BlobFullPath is not { } blob || !File.Exists(blob))
        {
            return (false, L10n.T("clip.imageLost"));
        }

        byte[] bytes;
        BitmapSource bitmap;
        try
        {
            (bytes, bitmap) = await Task.Run(() =>
            {
                var fileBytes = File.ReadAllBytes(blob);
                return (fileBytes, DecodePng(fileBytes));
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Error("读取图片缓存失败", ex);
            return (false, L10n.T("clip.writeFailed") + ex.Message);
        }

        try
        {
            var data = new DataObject();
            data.SetData(DataFormats.Bitmap, bitmap);
            data.SetData(PngFormat, new MemoryStream(bytes));
            Clipboard.SetDataObject(data, true);
            return (true, L10n.T("clip.copied"));
        }
        catch (Exception ex)
        {
            Log.Error("写入剪切板失败", ex);
            return (false, L10n.T("clip.writeFailed") + ex.Message);
        }
    }

    /// <summary>
    /// 构造拖放用的数据对象，不写剪贴板。条目没有可用内容时返回 null。
    /// 拖到资源管理器就是复制文件，拖到聊天软件就是附件，和我们主动粘贴走的是同一套数据。
    /// </summary>
    public static DataObject? CreateDragData(ClipboardEntry entry)
    {
        if (entry.Kind == EntryKind.Image)
        {
            return CreateImageDragData(entry);
        }

        return TryBuild(entry, false, out var data, out _) ? data : null;
    }

    /// <summary>
    /// 剪贴板位图没有源文件，只给 Bitmap 格式大多数程序不接（所以有的图片能拖、有的不能）。
    /// 导出成临时 PNG 再按文件拖，资源管理器、聊天软件都认。
    /// </summary>
    private static DataObject? CreateImageDragData(ClipboardEntry entry)
    {
        if (entry.BlobFullPath is not { } blob || !File.Exists(blob))
        {
            return null;
        }

        var data = new DataObject();

        try
        {
            // 程序数据统一放运行目录下的 data\，不写系统临时目录（C 盘）。
            var directory = AppPaths.DragDir;
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, entry.Id + ".png");
            File.Copy(blob, target, true);

            data.SetData(DataFormats.FileDrop, new[] { target });
            data.SetData(PreferredDropEffectFormat, new MemoryStream(BitConverter.GetBytes(DropEffectCopy)));
        }
        catch (Exception ex)
        {
            Log.Warn($"导出拖放图片失败：{ex.Message}");
        }

        // 同时带上位图，能直接接收图片的程序走这条路。
        try
        {
            var bytes = File.ReadAllBytes(blob);
            data.SetData(DataFormats.Bitmap, DecodePng(bytes));
            data.SetData(PngFormat, new MemoryStream(bytes));
        }
        catch (Exception ex)
        {
            Log.Warn($"读取拖放图片失败：{ex.Message}");
        }

        return data.GetDataPresent(DataFormats.FileDrop) || data.GetDataPresent(DataFormats.Bitmap)
            ? data
            : null;
    }

    /// <summary>按路径构造拖放数据，自动滤掉已经不存在或已移动的项。</summary>
    public static DataObject? CreateDragData(IEnumerable<string> paths)
    {
        var existing = paths
            .Where(path => File.Exists(path) || Directory.Exists(path))
            .ToArray();

        if (existing.Length == 0)
        {
            return null;
        }

        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, existing);
        data.SetData(PreferredDropEffectFormat, new MemoryStream(BitConverter.GetBytes(DropEffectCopy)));
        return data;
    }

    private static bool PutCore(ClipboardEntry entry, bool plainOnly, out string message)
    {
        message = string.Empty;

        try
        {
            if (!TryBuild(entry, plainOnly, out var data, out message))
            {
                return false;
            }

            // copy: true 让数据落到系统剪切板，本程序退出后依然可用。
            Clipboard.SetDataObject(data!, true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("写入剪切板失败", ex);
            message = L10n.T("clip.writeFailed") + ex.Message;
            return false;
        }
    }

    /// <summary>把条目转成 DataObject。PUT 和拖放共用，避免两处格式不一致。</summary>
    private static bool TryBuild(ClipboardEntry entry, bool plainOnly, out DataObject? data, out string message)
    {
        message = string.Empty;
        data = null;

        switch (entry.Kind)
        {
            case EntryKind.Text:
            case EntryKind.RichText:
                if (entry.Text is null)
                {
                    message = L10n.T("clip.textLost");
                    return false;
                }

                data = new DataObject();
                data.SetData(DataFormats.UnicodeText, entry.Text);
                if (!plainOnly && entry.Kind == EntryKind.RichText)
                {
                    if (!string.IsNullOrEmpty(entry.Rtf))
                    {
                        data.SetData(DataFormats.Rtf, entry.Rtf);
                    }

                    if (!string.IsNullOrEmpty(entry.Html))
                    {
                        data.SetData(DataFormats.Html, entry.Html);
                    }
                }

                message = plainOnly ? L10n.T("clip.copiedPlain") : L10n.T("clip.copied");
                return true;

            case EntryKind.Image:
                if (entry.BlobFullPath is not { } blob || !File.Exists(blob))
                {
                    message = L10n.T("clip.imageLost");
                    return false;
                }

                var bytes = File.ReadAllBytes(blob);
                data = new DataObject();
                data.SetData(DataFormats.Bitmap, DecodePng(bytes));
                data.SetData(PngFormat, new MemoryStream(bytes));
                message = L10n.T("clip.copied");
                return true;

            case EntryKind.Images:
            case EntryKind.Files:
                // 图片文件与普通文件共用同一套写回逻辑：只写路径，强制复制语义。
                var all = entry.Files ?? new List<string>();
                var existing = all.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
                if (existing.Length == 0)
                {
                    message = L10n.T("clip.filesLost");
                    return false;
                }

                data = new DataObject();
                data.SetData(DataFormats.FileDrop, existing);
                data.SetData(PreferredDropEffectFormat, new MemoryStream(BitConverter.GetBytes(DropEffectCopy)));
                message = existing.Length == all.Count
                    ? L10n.NF(existing.Length, "clip.copiedFiles.one", "clip.copiedFiles", existing.Length)
                    : L10n.F("clip.copiedFilesPartial", existing.Length, all.Count - existing.Length);
                return true;

            default:
                message = L10n.T("clip.unsupported");
                return false;
        }
    }

    private static BitmapSource DecodePng(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
