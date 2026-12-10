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
            Log.Warn($"生成文件预览失败：{sourcePath} | {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 只读解码一张图片并按最长边缩小，失败返回 false。可在后台线程调用。
    /// </summary>
    public static bool TryDecode(string sourcePath, int maxSide, out BitmapSource image)
    {
        image = null!;

        if (!CanPreview(sourcePath))
        {
            return false;
        }

        var info = new FileInfo(sourcePath);
        if (!info.Exists || info.Length <= 0 || info.Length > MaxSourceBytes)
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

        image = bitmap;
        return true;
    }
}
