using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;

namespace OatClipboard.Core;

internal sealed class CaptureDraft
{
    public EntryKind Kind;
    public string? Text;
    public string? Rtf;
    public string? Html;
    public List<string>? Files;
    public long Bytes;
    public string Hash = string.Empty;

    /// <summary>来源已经提供了 PNG 字节，无需重新编码。</summary>
    public byte[]? PngBytes;

    /// <summary>已冻结的位图，可在后台线程编码。</summary>
    public BitmapSource? Bitmap;

    public ClipboardEntry ToEntry() => new()
    {
        Kind = Kind,
        Text = Text,
        Rtf = Rtf,
        Html = Html,
        Files = Files,
        Bytes = Bytes,
        Hash = Hash,
        CreatedUtc = DateTime.UtcNow
    };
}

/// <summary>
/// 把剪切板内容读成草稿。必须在 UI(STA) 线程调用，且读出的数据要立刻取走，
/// 因为 IDataObject 可能随时失效。
/// </summary>
internal static class ClipboardCapture
{
    private const string CanIncludeFormat = "CanIncludeInClipboardHistory";
    private const string ExcludeFormat = "ExcludeClipboardContentFromMonitorProcessing";
    private const string PngFormat = "PNG";

    private const int MaxTextChars = 4_000_000;

    /// <summary>
    /// 富文本每个格式最多保留 50 万字符。RTF 会内嵌图片，一段 Word 内容就可能几 MB，
    /// 全部塞进索引会让每次保存都重写几十 MB，超限时只保留纯文本。
    /// </summary>
    private const int MaxRichChars = 500_000;

    /// <summary>
    /// 小体积 RTF 仍然保留，粘贴到 Word 时能还原内嵌图片等 HTML 表达不了的部分；
    /// 超过这个体积才丢弃（此时 HTML 仍保留基本格式）。
    /// </summary>
    private const int MaxStoredRtfChars = 512 * 1024;
    private const long MaxImageBytes = 64L * 1024 * 1024;

    /// <summary>超过这个数量只记日志，仍然完整保存路径，避免丢失用户的复制内容。</summary>
    private const int LargeFileListThreshold = 2000;

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public static IDataObject? TryGetDataObject()
    {
        for (var attempt = 1; attempt <= 6; attempt++)
        {
            try
            {
                return Clipboard.GetDataObject();
            }
            catch (Exception ex)
            {
                Log.Warn($"读取剪切板失败（第 {attempt} 次）：{ex.Message}");
                Thread.Sleep(25);
            }
        }

        return null;
    }

    public static bool TryRead(IDataObject data, out CaptureDraft draft, out string reason)
    {
        draft = new CaptureDraft();
        reason = string.Empty;

        try
        {
            if (IsExcluded(data))
            {
                reason = "来源标记为不参与剪切板历史";
                return false;
            }

            if (TryReadFiles(data, draft))
            {
                // 单个临时图片文件（聊天软件、截图工具常用）+ 同时有图像数据时，
                // 优先按图片存：临时文件随时会被清理，按路径引用很快就会失效。
                if (ShouldPreferImageDraft(draft, data))
                {
                    var imageDraft = new CaptureDraft();
                    if (TryReadImage(data, imageDraft))
                    {
                        draft = imageDraft;
                    }
                }

                return true;
            }

            var text = ReadString(data, DataFormats.UnicodeText);
            var hasRich = data.GetDataPresent(DataFormats.Rtf, true) || data.GetDataPresent(DataFormats.Html, true);
            var hasImage = data.GetDataPresent(DataFormats.Bitmap, true) || data.GetDataPresent(PngFormat, true);

            // 同时存在图片和富文本时优先富文本（表格、文档片段），否则图片优先。
            if (hasImage && (string.IsNullOrWhiteSpace(text) || !hasRich) && TryReadImage(data, draft))
            {
                return true;
            }

            if (string.IsNullOrEmpty(text))
            {
                reason = "内容为空或格式不受支持";
                return false;
            }

            if (text.Length > MaxTextChars)
            {
                reason = $"文本过大（{text.Length} 字符）";
                return false;
            }

            draft.Kind = hasRich ? EntryKind.RichText : EntryKind.Text;
            draft.Text = text;

            // 与 Windows 11 剪贴板历史保持一致：文本 + HTML 必备，RTF 只作为体积可控的补充。
            // 小体积 RTF 保留（Word 粘贴时内嵌图片更可靠），超大 RTF 丢弃以免索引被撑爆。
            var rtf = ReadString(data, DataFormats.Rtf, MaxRichChars);
            var html = ReadString(data, DataFormats.Html, MaxRichChars);
            draft.Rtf = rtf is not null && rtf.Length <= MaxStoredRtfChars ? rtf : null;
            draft.Html = html;
            draft.Bytes = Encoding.UTF8.GetByteCount(text);
            draft.Hash = HashText(text);
            return true;
        }
        catch (Exception ex)
        {
            reason = "读取异常：" + ex.Message;
            return false;
        }
    }

    public static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    public static string HashBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static string HashText(string text) => HashBytes(Encoding.UTF8.GetBytes(text));

    private static bool TryReadFiles(IDataObject data, CaptureDraft draft)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop, true))
        {
            return false;
        }

        object? value;
        try
        {
            value = data.GetData(DataFormats.FileDrop, true);
        }
        catch
        {
            return false;
        }

        var paths = value switch
        {
            string[] array => array,
            string single => new[] { single },
            _ => null
        };

        if (paths is null)
        {
            return false;
        }

        // 只保存路径引用，不读取文件内容，也不复制一份到缓存目录。
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            var trimmed = path.Trim();
            if (seen.Add(trimmed))
            {
                files.Add(trimmed);
            }
        }

        if (files.Count == 0)
        {
            return false;
        }

        if (files.Count > LargeFileListThreshold)
        {
            Log.Warn($"本次复制包含 {files.Count} 个文件，历史索引体积会明显增大");
        }

        // 去重指纹必须与顺序无关：同一批文件换个顺序复制不应产生新记录。
        var builder = new StringBuilder();
        foreach (var file in files.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            builder.Append(file.ToUpperInvariant()).Append('\n');
        }

        // 全部都是图片文件时归入图片分类，混了别的文件或文件夹才留在文件分类。
        draft.Kind = files.All(FilePreview.CanPreview) ? EntryKind.Images : EntryKind.Files;
        draft.Files = files;
        draft.Hash = HashText(builder.ToString());
        return true;
    }

    /// <summary>
    /// 判断是否应该放弃"文件路径"改存图片：仅在只有一个文件、它是图片、
    /// 而且位于临时目录，同时剪贴板确实提供了图像数据时才成立。
    /// </summary>
    private static bool ShouldPreferImageDraft(CaptureDraft draft, IDataObject data)
    {
        if (draft.Files is not { Count: 1 } files)
        {
            return false;
        }

        var path = files[0];
        if (!FilePreview.CanPreview(path) || !IsTemporaryFile(path))
        {
            return false;
        }

        return data.GetDataPresent(DataFormats.Bitmap, true) || data.GetDataPresent(PngFormat, true);
    }

    private static bool IsTemporaryFile(string path)
    {
        try
        {
            var temp = Path.GetTempPath();
            return !string.IsNullOrEmpty(temp) &&
                   path.StartsWith(temp, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadImage(IDataObject data, CaptureDraft draft)
    {
        draft.Kind = EntryKind.Image;

        var png = TryReadPng(data);
        if (png is not null)
        {
            draft.PngBytes = png;
            draft.Bytes = png.LongLength;
            draft.Hash = HashBytes(png);
            return true;
        }

        BitmapSource? source = null;
        try
        {
            source = data.GetData(DataFormats.Bitmap, true) as BitmapSource;
        }
        catch
        {
            // 继续尝试下面的兜底读取。
        }

        if (source is null)
        {
            try
            {
                source = Clipboard.GetImage();
            }
            catch
            {
                // 保持 source 为空。
            }
        }

        if (source is null)
        {
            return false;
        }

        if (source.IsFrozen)
        {
            draft.Bitmap = source;
            return true;
        }

        // 未冻结的位图绑定在当前线程，只能在 UI 线程立刻编码。
        try
        {
            draft.PngBytes = EncodePng(source);
            draft.Bytes = draft.PngBytes.LongLength;
            draft.Hash = HashBytes(draft.PngBytes);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("编码图片失败", ex);
            return false;
        }
    }

    private static byte[]? TryReadPng(IDataObject data)
    {
        if (!data.GetDataPresent(PngFormat, true))
        {
            return null;
        }

        try
        {
            var bytes = data.GetData(PngFormat, true) switch
            {
                Stream stream => ReadAll(stream),
                byte[] array => array,
                _ => null
            };

            if (bytes is null || bytes.Length < PngSignature.Length)
            {
                return null;
            }

            if (!bytes.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
            {
                return null;
            }

            if (bytes.LongLength > MaxImageBytes)
            {
                Log.Warn($"图片过大（{bytes.LongLength} 字节），已忽略");
                return null;
            }

            return bytes;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadString(IDataObject data, string format, int maxChars = int.MaxValue)
    {
        if (!data.GetDataPresent(format, true))
        {
            return null;
        }

        object? value;
        try
        {
            value = data.GetData(format, true);
        }
        catch
        {
            return null;
        }

        var text = value switch
        {
            string s => s,
            char[] chars => new string(chars),
            _ => null
        };

        if (text is null)
        {
            return null;
        }

        if (text.Length > maxChars)
        {
            Log.Warn($"富文本内容超过上限，已忽略（{format}，{text.Length} 字符）");
            return null;
        }

        return text;
    }

    /// <summary>密码管理器等程序会主动打标记，这类内容不进入历史。</summary>
    private static bool IsExcluded(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(ExcludeFormat, true))
            {
                return true;
            }

            if (!data.GetDataPresent(CanIncludeFormat, true))
            {
                return false;
            }

            return data.GetData(CanIncludeFormat, true) switch
            {
                bool flag => !flag,
                int number => number == 0,
                uint number => number == 0,
                Stream stream => ReadAll(stream) is { Length: > 0 } bytes && bytes.All(b => b == 0),
                byte[] bytes => bytes.Length > 0 && bytes.All(b => b == 0),
                _ => false
            };
        }
        catch
        {
            return false;
        }
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
