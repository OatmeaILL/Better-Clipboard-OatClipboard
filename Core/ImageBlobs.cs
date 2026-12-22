using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OatClipboard.Core;

/// <summary>
/// 图片缓存写入：原图存一份，另存一张小缩略图给列表用。
/// 尺寸直接从 PNG 头读取，缩略图按需降采样解码，避免为小图解码整张大图。
/// </summary>
internal static class ImageBlobs
{
    private const int ThumbMaxSide = 192;

    public static bool TryWrite(string id, byte[] pngBytes, out int width, out int height)
    {
        width = 0;
        height = 0;

        try
        {
            // 先校验 PNG 头和结束块再落盘：截断的 PNG 落盘后既显示不了也写不回剪贴板。
            if (!TryReadPngSize(pngBytes, out width, out height))
            {
                Log.Warn("无法从 PNG 头读取尺寸");
                return false;
            }

            if (!HasPngEnd(pngBytes))
            {
                Log.Warn("PNG 数据不完整（缺少 IEND）");
                return false;
            }

            var blobPath = SafeFile.ResolveOwned(AppPaths.BlobsDir, id + ".png");
            File.WriteAllBytes(blobPath, pngBytes);

            try
            {
                var thumbPath = SafeFile.ResolveOwned(AppPaths.ThumbsDir, id + ".png");
                File.WriteAllBytes(thumbPath, ClipboardCapture.EncodePng(DecodeThumb(pngBytes)));
            }
            catch (Exception ex)
            {
                // 缩略图失败不影响原图，列表会退回显示类型图标。
                Log.Error("生成缩略图失败", ex);
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Error("写入图片缓存失败", ex);
            return false;
        }
    }

    private static BitmapSource DecodeThumb(byte[] pngBytes)
    {
        using var stream = new MemoryStream(pngBytes, false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;

        if (TryReadPngSize(pngBytes, out var width, out var height))
        {
            if (width >= height && width > ThumbMaxSide)
            {
                image.DecodePixelWidth = ThumbMaxSide;
            }
            else if (height > width && height > ThumbMaxSide)
            {
                image.DecodePixelHeight = ThumbMaxSide;
            }
        }

        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>
    /// 检查 PNG 是否包含结束块 IEND。只读 PNG 字节的来源可能先挂出截断的流，
    /// 仅凭签名和 IHDR 无法判断数据是否完整。允许文件末尾有极少量附加字节。
    /// </summary>
    internal static bool HasPngEnd(byte[] bytes)
    {
        if (bytes.Length < 20)
        {
            return false;
        }

        var start = Math.Max(8, bytes.Length - 32);
        for (var index = bytes.Length - 4; index >= start; index--)
        {
            if (bytes[index] == (byte)'I' &&
                bytes[index + 1] == (byte)'E' &&
                bytes[index + 2] == (byte)'N' &&
                bytes[index + 3] == (byte)'D')
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryReadPngSize(byte[] bytes, out int width, out int height)
    {
        width = 0;
        height = 0;

        if (bytes.Length < 24)
        {
            return false;
        }

        // PNG 的 IHDR 固定在文件头：8 字节签名 + 4 字节长度 + 4 字节 "IHDR" + 宽 + 高。
        if (bytes[12] != (byte)'I' || bytes[13] != (byte)'H' || bytes[14] != (byte)'D' || bytes[15] != (byte)'R')
        {
            return false;
        }

        width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
        height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
        return width > 0 && height > 0;
    }
}
