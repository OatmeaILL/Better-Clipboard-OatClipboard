using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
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

    /// <summary>图片分辨率超过上限被拒收：这类失败重试也没用。</summary>
    public bool TooLarge;

    /// <summary>大图只保留文件引用，没有复制像素副本。</summary>
    public bool ReferenceOnly;

    /// <summary>读到剪贴板内容的时刻；异步编码完成入库时排序仍以它为准。</summary>
    public DateTime CapturedUtc = DateTime.UtcNow;

    public ClipboardEntry ToEntry() => new()
    {
        Kind = Kind,
        Text = Text,
        Rtf = Rtf,
        Html = Html,
        Files = Files,
        Bytes = Bytes,
        Hash = Hash,
        IsReferenceOnly = ReferenceOnly,
        CreatedUtc = CapturedUtc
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

    /// <summary>Win32 剪贴板位图格式：CF_BITMAP / CF_DIB / CF_DIBV5。</summary>
    private const uint CfBitmap = 2;
    private const uint CfDib = 8;
    private const uint CfDibV5 = 17;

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

    /// <summary>
    /// 超过这个像素数直接跳过。Bgra32 下 64 MP 约 256 MB，
    /// 再往上光是一份独立副本就上 GB，编码时会直接把进程撑爆。
    /// 8K（33 MP）仍在上限内，普通截图远低于它。
    /// </summary>
    private const long MaxImagePixels = 64_000_000;

    /// <summary>超过这个数量只记日志，仍然完整保存路径，避免丢失用户的复制内容。</summary>
    private const int LargeFileListThreshold = 2000;

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public static IDataObject? TryGetDataObject()
    {
        // 只做很短的同步重试：更长的等待交给 CaptureService 的补读（异步、不阻塞界面线程）。
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                return Clipboard.GetDataObject();
            }
            catch (Exception ex)
            {
                Log.Warn($"读取剪切板失败（第 {attempt} 次）：{ex.Message}");
                if (attempt < 3)
                {
                    Thread.Sleep(10);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 取当前剪贴板所有者的进程名（不含 .exe），用于“排除的应用”名单。
    /// 读不到时返回 null，调用方按不排除处理。
    /// </summary>
    public static string? GetOwnerProcessName()
    {
        try
        {
            var owner = GetClipboardOwner();
            if (owner == IntPtr.Zero)
            {
                return null;
            }

            GetWindowThreadProcessId(owner, out var processId);
            if (processId == 0)
            {
                return null;
            }

            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    public static bool TryRead(IDataObject data, out CaptureDraft draft, out string reason, out bool retryable)
    {
        draft = new CaptureDraft();
        reason = string.Empty;
        retryable = false;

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
            // WPF 的 GetDataPresent(Bitmap, true) 对只提供 DIB/DIBV5 的剪贴板（截图软件常见）
            // 会偶发返回 false，而 GetFormats 仍列出 Bitmap / DeviceIndependentBitmap / Format17。
            // 这里按格式名兜底判定，避免把明明是图片的剪贴板当成“内容为空”直接跳过。
            var hasImage = data.GetDataPresent(DataFormats.Bitmap, true)
                || data.GetDataPresent(PngFormat, true)
                || HasImageFormatName(data);

            // 同时存在图片和富文本时优先富文本（表格、文档片段），否则图片优先。
            if (hasImage && (string.IsNullOrWhiteSpace(text) || !hasRich) && TryReadImage(data, draft))
            {
                return true;
            }

            if (string.IsNullOrEmpty(text))
            {
                // 带上实际格式：截图工具偶尔只给位图，格式列表能直接说明是哪一种没读到。
                if (draft.TooLarge)
                {
                    reason = "图片分辨率过大，已跳过";
                }
                else
                {
                    reason = hasImage
                        ? "只有图片数据但读取失败（格式：" + SafeFormats(data) + "）"
                        : "内容为空或格式不受支持（格式：" + SafeFormats(data) + "）";
                    retryable = hasImage;
                }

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
            // 小体积 RTF 保留（Word 粘贴时内嵌图片更可靠），超过 MaxStoredRtfChars 的直接丢弃，
            // 由 HTML 保住基本格式，避免每次保存都重写几十 MB 索引。
            draft.Rtf = ReadString(data, DataFormats.Rtf, MaxStoredRtfChars);
            draft.Html = ReadString(data, DataFormats.Html, MaxRichChars);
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

    /// <summary>
    /// 文件类条目的去重指纹：大写路径按字典序排序后以换行连接，与选择顺序无关。
    /// 从记录里移除文件后必须用它重算，否则裁剪过的记录会和原来的文件集共用同一个哈希。
    /// </summary>
    public static string HashFiles(IEnumerable<string> files)
    {
        var builder = new StringBuilder();
        foreach (var file in files.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            builder.Append(file.ToUpperInvariant()).Append('\n');
        }

        return HashText(builder.ToString());
    }

    /// <summary>
    /// 按像素算哈希，而不是按编码后的字节：同一张图可能以 DIB、PNG 两种编码进来，
    /// 字节不同但内容一致，只有按像素算才能去重。
    /// 统一按 Bgra32 处理：位图路径本来没有 alpha（拷成 Bgr32 后 alpha 视为 255），
    /// 带透明通道的 PNG 仍能在哈希里保留差异。
    /// 分块读取，单次缓冲控制在 80 KB 以内：整张图的像素缓冲会直接进大对象堆，
    /// 一张 4K 图就是 33 MB，正是复制大图时内存骤升的主要来源。
    /// </summary>
    public static string HashPixels(BitmapSource source)
    {
        var normalized = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        var width = normalized.PixelWidth;
        var height = normalized.PixelHeight;
        var stride = width * 4;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes(width));
        hash.AppendData(BitConverter.GetBytes(height));

        var rowsPerChunk = Math.Max(1, 80_000 / stride);
        var buffer = new byte[stride * Math.Min(rowsPerChunk, height)];

        for (var y = 0; y < height; y += rowsPerChunk)
        {
            var rows = Math.Min(rowsPerChunk, height - y);
            normalized.CopyPixels(new Int32Rect(0, y, width, rows), buffer, stride, 0);
            hash.AppendData(buffer, 0, rows * stride);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>把 PNG 字节解码成可跨线程使用的位图；失败返回 null，由调用方回退到字节哈希。</summary>
    public static BitmapSource? DecodePng(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception ex)
        {
            Log.Warn("解码 PNG 失败：" + ex.Message);
            return null;
        }
    }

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
        // 全部都是图片文件时归入图片分类，混了别的文件或文件夹才留在文件分类。
        draft.Kind = files.All(FilePreview.CanPreview) ? EntryKind.Images : EntryKind.Files;
        draft.Files = files;
        draft.Hash = HashFiles(files);

        // 单张大图哪怕没有位图副本，也只是"引用"：界面要标出来，提示里说明失效风险。
        if (files.Count == 1 && draft.Kind == EntryKind.Images && IsLargeFile(files[0]))
        {
            draft.ReferenceOnly = true;
        }

        return true;
    }

    /// <summary>
    /// 超过这个体积的单张图片只保留文件引用，不再复制像素：
    /// 复制一份要多占同样大小的缓存，还要额外解码 + 编码，收益抵不上成本。
    /// 代价是源文件被移动或清理后条目会失效，界面会显示"仅引用"并在提示里说明。
    /// </summary>
    private const long LargeReferenceBytes = 16L * 1024 * 1024;

    /// <summary>
    /// 判断是否应该放弃"文件路径"改存图片：只有一个图片文件，
    /// 且剪贴板同时提供了图像数据（截图工具、聊天软件都这么做）。
    /// 这些路径通常是对方的临时缓存，随时会被清理，存像素才持久；
    /// 动图例外——像素化就只剩第一帧，宁可保留路径。
    /// </summary>
    private static bool ShouldPreferImageDraft(CaptureDraft draft, IDataObject data)
    {
        if (draft.Files is not { Count: 1 } files)
        {
            return false;
        }

        if (!FilePreview.CanPreview(files[0]) || IsAnimatedImage(files[0]))
        {
            return false;
        }

        if (IsLargeFile(files[0]))
        {
            draft.ReferenceOnly = true;
            return false;
        }

        return data.GetDataPresent(DataFormats.Bitmap, true) || data.GetDataPresent(PngFormat, true);
    }

    private static bool IsLargeFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > LargeReferenceBytes;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 按文件内容判断是不是动图，不能只看扩展名：
    /// 聊天软件的动图缓存常把 APNG 存成 .png，扩展名看不出来。
    /// </summary>
    private static bool IsAnimatedImage(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var header = new byte[16];
            var read = stream.Read(header, 0, header.Length);
            if (read < 6)
            {
                return false;
            }

            // GIF87a / GIF89a
            if (header[0] == 'G' && header[1] == 'I' && header[2] == 'F')
            {
                return true;
            }

            // APNG：PNG 里带 acTL 块
            if (read >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
            {
                return ContainsAscii(stream, "acTL");
            }

            // 动画 WebP：RIFF....WEBP 且带 ANIM 块
            if (read >= 12 && header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F' &&
                header[8] == 'W' && header[9] == 'E' && header[10] == 'B' && header[11] == 'P')
            {
                return ContainsAscii(stream, "ANIM");
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>在文件开头 64 KB 内查找 ASCII 标记；只用于判断动画，不解析完整格式。</summary>
    private static bool ContainsAscii(Stream stream, string token)
    {
        stream.Position = 0;
        var buffer = new byte[64 * 1024];
        var read = stream.Read(buffer, 0, buffer.Length);
        var pattern = Encoding.ASCII.GetBytes(token);
        return buffer.AsSpan(0, read).IndexOf(pattern) >= 0;
    }

    private static bool TryReadImage(IDataObject data, CaptureDraft draft)
    {
        draft.Kind = EntryKind.Image;

        var png = TryReadPng(data);
        if (png is not null)
        {
            // PNG 头里有宽高：字节很小但分辨率离谱的图同样不能收。
            if (ImageBlobs.TryReadPngSize(png, out var pngWidth, out var pngHeight) &&
                (long)pngWidth * pngHeight > MaxImagePixels)
            {
                draft.TooLarge = true;
                Log.Warn($"图片分辨率过大（{pngWidth}×{pngHeight}），已跳过");
                return false;
            }

            draft.PngBytes = png;
            draft.Bytes = png.LongLength;
            draft.Hash = HashBytes(png);
            return true;
        }

        // 截图工具（QQ、微信等）常在设置完剪贴板后仍占着数据源，
        // 紧接着的跨进程取图会以"应用程序忙"失败；隔一会儿再取通常就好了。
        // 只失败一次就放弃的话，这张图不会再有第二次事件，等于永久丢失。
        BitmapSource? source = null;
        string? lastError = null;

        // 只多试一次、等 10ms：更长的等待交给 CaptureService 的异步补读，
        // 避免在一次事件里长时间占用 UI 线程（之前最长会卡近 200ms）。
        for (var attempt = 1; attempt <= 2 && source is null; attempt++)
        {
            try
            {
                source = data.GetData(DataFormats.Bitmap, true) as BitmapSource;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }

            if (source is null)
            {
                try
                {
                    source = Clipboard.GetImage();
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
            }

            if (source is null && attempt < 2)
            {
                Thread.Sleep(10);
            }
        }

        if (source is null)
        {
            // WPF 这条路径对只含 DIB/DIBV5 的剪贴板并不可靠：有的来源 GetData(Bitmap) 与
            // Clipboard.GetImage() 都拿不到像素（日志里 "只有图片数据但读取失败"）。
            // 直接用 Win32 读 DIB 头 + GDI 句柄兜底，截图软件只给 DIB 时也能收进来。
            source = ReadDibFromClipboard();
        }

        if (source is null)
        {
            // 两次都失败才留一行日志；逐次记录会让一次失败刷出好几行。
            if (lastError is not null)
            {
                Log.Warn("读取剪贴板图片失败：" + lastError);
            }

            return false;
        }

        // 先按分辨率拦一次，避免为一个上亿像素的位图再拷一份、再编码一次。
        if ((long)source.PixelWidth * source.PixelHeight > MaxImagePixels)
        {
            draft.TooLarge = true;
            Log.Warn($"图片分辨率过大（{source.PixelWidth}×{source.PixelHeight}），已跳过");
            return false;
        }

        // 剪贴板位图可能在事件返回后失效，先在自己这边拷一份独立像素；
        // 顺带丢掉 alpha：CF_BITMAP/CF_DIB 本身没有 alpha，微信会写出全 0 的假 alpha，
        // 原样编码就会得到全透明 PNG，粘贴出来是空白。
        try
        {
            draft.Bitmap = DetachOpaque(source);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("复制剪贴板位图失败，改为当前线程编码：" + ex.Message);
        }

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

    /// <summary>
    /// 把位图拷成不带 alpha 的独立副本。丢 alpha 是有意的：
    /// CF_BITMAP / CF_DIB 不携带 alpha，部分工具（微信）写出的 DIBV5 alpha 全是 0，
    /// 若保留就会得到一张全透明图。真正需要透明的图片通常同时提供 PNG 格式，
    /// 走的是另一条分支，不受影响。
    /// </summary>
    private static BitmapSource DetachOpaque(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        var copy = new WriteableBitmap(converted);
        copy.Freeze();
        return copy;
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
                Stream stream => ReadAll(stream, MaxImageBytes + 1),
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

            if (!ImageBlobs.HasPngEnd(bytes))
            {
                // 来源还没把 PNG 写完（或流被截断）：不当作成功，交给补读或回退到其它图片格式。
                Log.Warn("PNG 数据不完整，等待重试");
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
                Stream stream => ReadAll(stream, 64) is { Length: > 0 } bytes && bytes.All(b => b == 0),
                byte[] bytes => bytes.Length > 0 && bytes.All(b => b == 0),
                _ => false
            };
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 读取流全部字节，超过 maxBytes 直接返回 null（避免异常大的流在 UI 线程一次性分配内存）。
    /// </summary>
    private static byte[]? ReadAll(Stream stream, long maxBytes)
    {
        if (maxBytes <= 0)
        {
            maxBytes = 1;
        }

        // 已知长度时一次性分配精确数组，避免 MemoryStream 扩容 + ToArray 的双份拷贝
        // （PNG 上限 64 MB，原来峰值会瞬时多分配一倍）。
        if (stream.CanSeek)
        {
            var remaining = stream.Length - stream.Position;
            if (remaining < 0 || remaining > maxBytes || remaining > int.MaxValue)
            {
                return null;
            }

            if (remaining == 0)
            {
                return Array.Empty<byte>();
            }

            var exact = new byte[remaining];
            var read = 0;
            while (read < exact.Length)
            {
                var count = stream.Read(exact, read, exact.Length - read);
                if (count <= 0)
                {
                    break;
                }

                read += count;
            }

            if (read != exact.Length)
            {
                Array.Resize(ref exact, read);
            }

            return exact;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;
        int readCount;
        while ((readCount = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            total += readCount;
            if (total > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, readCount);
        }

        return buffer.ToArray();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr hMem);

    /// <summary>枚举格式只用于日志，本身失败不应影响主流程。</summary>
    private static string SafeFormats(IDataObject data)
    {
        var formats = TryGetFormatNames(data);
        if (formats is null)
        {
            return "无法枚举";
        }

        return formats.Length == 0 ? "无" : string.Join(", ", formats);
    }

    private static string[]? TryGetFormatNames(IDataObject data)
    {
        try
        {
            return data.GetFormats(false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 格式名里是否有位图类格式。截图软件常只给 Bitmap / DeviceIndependentBitmap / Format17
    /// （CF_DIBV5 的默认名），WPF 的 GetDataPresent(Bitmap, true) 对它们并不总返回 true。
    /// </summary>
    private static bool HasImageFormatName(IDataObject data)
    {
        var formats = TryGetFormatNames(data);
        if (formats is null)
        {
            return false;
        }

        foreach (var format in formats)
        {
            if (format.Equals(DataFormats.Bitmap, StringComparison.OrdinalIgnoreCase) ||
                format.Equals(DataFormats.Dib, StringComparison.OrdinalIgnoreCase) ||
                format.Equals("Format17", StringComparison.OrdinalIgnoreCase) ||
                format.Equals(PngFormat, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Win32 兜底读取：按 CF_DIBV5 / CF_DIB / CF_BITMAP 顺序直接取剪贴板位图。
    /// 供 WPF 的 GetData(Bitmap) 与 Clipboard.GetImage() 都返回 null 时使用。
    /// 必须在 STA 线程调用。
    /// </summary>
    private static BitmapSource? ReadDibFromClipboard()
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    foreach (var format in new[] { CfDibV5, CfDib })
                    {
                        var handle = GetClipboardData(format);
                        if (handle == IntPtr.Zero)
                        {
                            continue;
                        }

                        var dib = ReadGlobalBytes(handle, MaxImageBytes + 1024 * 1024);
                        if (dib is null || dib.Length < 40)
                        {
                            continue;
                        }

                        var decoded = DecodeDib(dib);
                        if (decoded is not null)
                        {
                            return decoded;
                        }
                    }

                    var hBitmap = GetClipboardData(CfBitmap);
                    if (hBitmap != IntPtr.Zero)
                    {
                        try
                        {
                            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                                hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            source.Freeze();
                            return source;
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("从 CF_BITMAP 读取位图失败：" + ex.Message);
                        }
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }

            if (attempt < 3)
            {
                Thread.Sleep(10);
            }
        }

        return null;
    }

    private static byte[]? ReadGlobalBytes(IntPtr handle, long maxBytes)
    {
        var size = (long)GlobalSize(handle).ToUInt64();
        if (size <= 0 || size > maxBytes || size > int.MaxValue)
        {
            return null;
        }

        var pointer = GlobalLock(handle);
        if (pointer == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new byte[size];
            Marshal.Copy(pointer, buffer, 0, buffer.Length);
            return buffer;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    /// <summary>
    /// 把剪贴板里的 CF_DIB / CF_DIBV5 原始字节（不含 14 字节 BMP 文件头）包装成 BMP 交给 WIC 解码。
    /// 比手写像素格式转换稳：24/32 位、自底向上/自顶向下、BITFIELDS 掩码都由解码器处理。
    /// </summary>
    private static BitmapSource? DecodeDib(byte[] dib)
    {
        if (dib.Length < 40)
        {
            return null;
        }

        var headerSize = BitConverter.ToInt32(dib, 0);
        if (headerSize < 40 || headerSize > dib.Length)
        {
            return null;
        }

        var width = BitConverter.ToInt32(dib, 4);
        var heightRaw = BitConverter.ToInt32(dib, 8);
        if (width <= 0 || heightRaw == 0)
        {
            return null;
        }

        var height = Math.Abs((long)heightRaw);
        if ((long)width * height > MaxImagePixels)
        {
            Log.Warn($"剪贴板 DIB 分辨率过大（{width}×{height}），已跳过");
            return null;
        }

        var bitCount = BitConverter.ToUInt16(dib, 14);
        var compression = BitConverter.ToInt32(dib, 16);
        var clrUsed = (uint)BitConverter.ToInt32(dib, 32);

        // 40 字节的 BITMAPINFOHEADER 带 BI_BITFIELDS / BI_ALPHABITFIELDS 时，掩码紧跟在头后面。
        var extraMaskBytes = 0;
        if (headerSize == 40 && compression == 6)
        {
            extraMaskBytes = 16;
        }
        else if (headerSize == 40 && compression == 3)
        {
            extraMaskBytes = 12;
        }

        var paletteBytes = 0;
        if (bitCount <= 8)
        {
            var colors = clrUsed != 0 ? clrUsed : (1u << bitCount);
            paletteBytes = (int)Math.Min(colors, 256u) * 4;
        }

        var pixelOffset = 14 + headerSize + extraMaskBytes + paletteBytes;
        if (pixelOffset >= 14 + dib.Length)
        {
            return null;
        }

        try
        {
            var bmp = new byte[14 + dib.Length];
            bmp[0] = (byte)'B';
            bmp[1] = (byte)'M';
            BitConverter.TryWriteBytes(bmp.AsSpan(2, 4), bmp.Length);
            BitConverter.TryWriteBytes(bmp.AsSpan(10, 4), pixelOffset);
            Buffer.BlockCopy(dib, 0, bmp, 14, dib.Length);

            using var stream = new MemoryStream(bmp, false);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame.PixelWidth > 0 && frame.PixelHeight > 0 ? frame : null;
        }
        catch (Exception ex)
        {
            Log.Warn("解码剪贴板 DIB 失败：" + ex.Message);
            return null;
        }
    }

}
