using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OatClipboard.Core;

/// <summary>
/// 为带路径的条目生成缩略图：只有图片文件才有意义。
/// 全程只读源文件，用 OnLoad 解码后立刻释放句柄，绝不写入、移动或删除用户文件。
/// </summary>
internal static class FilePreview
{
    private const int ThumbMaxSide = 192;

    /// <summary>超过这个体积的源文件不做预览，避免解一张几亿像素的图把内存撑爆。</summary>
    private const long MaxSourceBytes = 32L * 1024 * 1024;

    /// <summary>
    /// 单张图片允许解码的最大像素数。文件体积小不代表像素少：高压缩比的 PNG/TIFF
    /// 可以远小于体积上限却解出上亿像素（Bgra32 下每 64MP 约 256 MB）。
    /// </summary>
    private const long MaxSourcePixels = 64_000_000;

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"
    };

    public static bool CanPreview(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var extension = Path.GetExtension(path);
        return !string.IsNullOrEmpty(extension) && SupportedExtensions.Contains(extension);
    }

    /// <summary>尝试生成缩略图，成功返回 true。缩略图文件名固定为条目 id + .png。</summary>
    public static bool TryCreate(string sourcePath, string id)
    {
        try
        {
            if (!TryDecode(sourcePath, ThumbMaxSide, out var image))
            {
                return false;
            }

            var target = SafeFile.ResolveOwned(AppPaths.ThumbsDir, id + ".png");
            File.WriteAllBytes(target, ClipboardCapture.EncodePng(image));
            return true;
        }
        catch (Exception ex)
        {
            // 日志不写用户文件路径，只留异常类型与消息。
            Log.Warn($"生成文件预览失败：{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 只读解码一张图片并按最长边缩小，失败返回 false。可在后台线程调用。
    /// maxBytes 默认沿用缩略图的上限；图片预览器可以放宽，但仍要挡住异常大的文件。
    /// </summary>
    public static bool TryDecode(
        string sourcePath,
        int maxSide,
        out BitmapSource image,
        long maxBytes = MaxSourceBytes,
        long maxPixels = MaxSourcePixels)
    {
        image = null!;

        if (!CanPreview(sourcePath))
        {
            return false;
        }

        var info = new FileInfo(sourcePath);
        if (!info.Exists || info.Length <= 0 || info.Length > maxBytes)
        {
            return false;
        }

        // 用文件流而不是 UriSource：文件名里带 # 或 % 时 Uri 会解析错误；
        // 共享读、允许删除，OnLoad 解码完立刻关闭句柄，绝不长期占用源文件。
        using var stream = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        if ((long)width * height > maxPixels)
        {
            // 日志不写用户文件路径，只记录尺寸事实。
            Log.Warn($"图片像素尺寸过大，已跳过预览：{width}×{height}");
            return false;
        }

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;

        // 按最长边缩放：小图不放大，极端竖长图也不会解出上亿像素。
        var scale = (double)maxSide / Math.Max(width, height);
        if (scale < 1)
        {
            if (width >= height)
            {
                bitmap.DecodePixelWidth = Math.Max(1, (int)Math.Round(width * scale));
            }
            else
            {
                bitmap.DecodePixelHeight = Math.Max(1, (int)Math.Round(height * scale));
            }
        }

        stream.Position = 0;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();

        // 手机照片常用 EXIF Orientation 标记方向，WPF 解码器不会自动旋转。
        // 在解码出口统一转正，缩略图与图片预览就都不会把竖拍照片横着显示。
        var orientation = MayHaveExifOrientation(sourcePath) ? ReadOrientation(frame) : 1;
        if (orientation is >= 2 and <= 8)
        {
            // 2/3/4 只翻转或旋转，尺寸不变；5~8 还要交换宽高。
            double imageWidth = bitmap.PixelWidth;
            double imageHeight = bitmap.PixelHeight;
            var matrix = orientation switch
            {
                2 => new Matrix(-1, 0, 0, 1, imageWidth, 0),      // 水平翻转
                3 => new Matrix(-1, 0, 0, -1, imageWidth, imageHeight), // 旋转 180°
                4 => new Matrix(1, 0, 0, -1, 0, imageHeight),      // 垂直翻转
                5 => new Matrix(0, 1, 1, 0, 0, 0),                 // 主对角线翻转
                6 => new Matrix(0, 1, -1, 0, imageHeight, 0),      // 顺时针 90°
                7 => new Matrix(0, -1, -1, 0, imageHeight, imageWidth), // 副对角线翻转
                _ => new Matrix(0, -1, 1, 0, 0, imageWidth)        // 逆时针 90°
            };

            var transformed = new TransformedBitmap(bitmap, new MatrixTransform(matrix));
            transformed.Freeze();
            image = transformed;
            return true;
        }

        image = bitmap;
        return true;
    }

    /// <summary>
    /// 只对可能带 EXIF 的格式查元数据。PNG/GIF/BMP 等格式查询会抛不支持异常，
    /// 每次缩略图解码都走一遍异常开销没有意义。
    /// </summary>
    private static bool MayHaveExifOrientation(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>读取 EXIF Orientation（1 为正常方向）；读不到就按正常方向处理。</summary>
    private static int ReadOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is not BitmapMetadata metadata)
            {
                return 1;
            }

            // JPEG 的 Orientation 在 app1/ifd 下；TIFF 等格式直接从 ifd 开始。
            foreach (var query in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
            {
                var value = metadata.GetQuery(query);
                if (value is ushort orientation)
                {
                    return orientation;
                }

                if (value is int number)
                {
                    return number;
                }
            }
        }
        catch (Exception)
        {
            // 有的格式不支持元数据查询或读取，按正常方向处理即可。
        }

        return 1;
    }
}
