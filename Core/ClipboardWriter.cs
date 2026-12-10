using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace MaiCopy.Core;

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

    private static bool PutCore(ClipboardEntry entry, bool plainOnly, out string message)
    {
        message = string.Empty;

        try
        {
            var data = new DataObject();

            switch (entry.Kind)
            {
                case EntryKind.Text:
                case EntryKind.RichText:
                    if (entry.Text is null)
                    {
                        message = "文本内容已丢失";
                        return false;
                    }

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

                    message = plainOnly ? "已复制纯文本" : "已复制";
                    break;

                case EntryKind.Image:
                    if (entry.BlobFullPath is not { } blob || !File.Exists(blob))
                    {
                        message = "图片缓存已丢失";
                        return false;
                    }

                    var bytes = File.ReadAllBytes(blob);
                    data.SetData(DataFormats.Bitmap, DecodePng(bytes));
                    data.SetData(PngFormat, new MemoryStream(bytes));
                    message = "已复制图片";
                    break;

                case EntryKind.Images:
                case EntryKind.Files:
                    // 图片文件与普通文件共用同一套写回逻辑：只写路径，强制复制语义。
                    var all = entry.Files ?? new List<string>();
                    var existing = all.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
                    if (existing.Length == 0)
                    {
                        message = "源文件已不存在，未写入剪切板";
                        return false;
                    }

                    data.SetData(DataFormats.FileDrop, existing);
                    data.SetData(PreferredDropEffectFormat, new MemoryStream(BitConverter.GetBytes(DropEffectCopy)));
                    message = existing.Length == all.Count
                        ? $"已复制 {existing.Length} 项"
                        : $"已复制 {existing.Length} 项，{all.Count - existing.Length} 项已不存在";
                    break;

                default:
                    message = "不支持的条目类型";
                    return false;
            }

            // copy: true 让数据落到系统剪切板，本程序退出后依然可用。
            Clipboard.SetDataObject(data, true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("写入剪切板失败", ex);
            message = "写入剪切板失败：" + ex.Message;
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
