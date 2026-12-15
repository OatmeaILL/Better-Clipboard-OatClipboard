using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OatClipboard.Core;

/// <summary>
/// GIF 动图加载与播放：只保存每帧的原始索引数据和帧属性，
/// 播放时在单块画布上逐帧叠加合成，不再一次性生成全部完整帧。
/// 这样 720×540×55 帧的动图常驻约 20 MB（旧实现约 82 MB 完整帧 + 解码峰值），
/// 并且每次只向预览窗输出当前这一帧。
///
/// 注意：WPF 的 GifBitmapDecoder 给出的是未合成的子帧（尺寸取帧描述符，
/// 带 Left/Top 偏移和处置方式），直接显示会缺块、黑条、错位，
/// 所以这里自己按 GIF 规范合成。只在预览窗后台线程加载，播放时在界面线程调用。
/// </summary>
internal static class GifAnimation
{
    /// <summary>所有帧合计的最大像素数（8 位索引数据下约 32 MB），超过不播放。</summary>
    private const long MaxTotalPixels = 32_000_000;

    /// <summary>画布最大像素数：决定常驻画布与"上一帧"备份的最大占用（Bgra32 约 16 MB / 8 MB）。</summary>
    private const long MaxCanvasPixels = 4_000_000;

    /// <summary>单边上限，避免超长条图超出 WPF 位图尺寸限制。</summary>
    private const int MaxCanvasSide = 8192;

    /// <summary>单帧最长按 10 秒算，避免异常元数据把画面卡住。</summary>
    private const int MaxDelayMs = 10_000;

    /// <summary>默认每帧 10 毫秒（GIF 延时单位是 1/100 秒）。</summary>
    private const int DefaultDelayMs = 100;

    internal sealed class Frame
    {
        public int Left;
        public int Top;
        public int Width;
        public int Height;
        public int Disposal;
        public int TransparentIndex;
        public int DelayMs;

        /// <summary>索引帧为 8 位索引（1 字节/像素）；非索引帧为 Bgra32（4 字节/像素）。</summary>
        public byte[] Pixels = Array.Empty<byte>();
        public int Stride;
        public bool Indexed;
        public byte[] PaletteBgra = Array.Empty<byte>();
        public int PaletteCount;
    }

    internal sealed class Data
    {
        private readonly List<Frame> _frames = new();
        private readonly int _canvasWidth;
        private readonly int _canvasHeight;

        private int _index = -1;
        private int _pendingLeft;
        private int _pendingTop;
        private int _pendingWidth;
        private int _pendingHeight;
        private int _pendingDisposal;
        private byte[]? _previous;

        public Data(int canvasWidth, int canvasHeight)
        {
            _canvasWidth = canvasWidth;
            _canvasHeight = canvasHeight;
            Canvas = new byte[canvasWidth * canvasHeight * 4];
        }

        public int Width => _canvasWidth;
        public int Height => _canvasHeight;
        public int Stride => _canvasWidth * 4;
        public int FrameCount => _frames.Count;

        /// <summary>当前合成好的画布（Bgra32），直接交给 WriteableBitmap.WritePixels。</summary>
        public byte[] Canvas { get; }

        internal void AddFrame(Frame frame) => _frames.Add(frame);

        /// <summary>回到第一帧前清空画布和播放状态。</summary>
        public void Reset()
        {
            Array.Clear(Canvas, 0, Canvas.Length);
            _index = -1;
            _pendingDisposal = 0;
        }

        /// <summary>
        /// 推进到下一帧并合成到画布，返回该帧应显示的毫秒数。
        /// 首次调用会合成第一帧。
        /// </summary>
        public int Advance()
        {
            if (_frames.Count == 0)
            {
                return DefaultDelayMs;
            }

            if (_index < 0)
            {
                _index = 0;
            }
            else
            {
                ApplyPendingDisposal();
                _index++;
                if (_index >= _frames.Count)
                {
                    // 循环回到开头时从干净画布重新叠加，和首轮显示保持一致。
                    Array.Clear(Canvas, 0, Canvas.Length);
                    _pendingDisposal = 0;
                    _index = 0;
                }
            }

            var frame = _frames[_index];

            // 处置方式 3（恢复上一帧）要求在绘制当前帧前留一份画布快照。
            if (frame.Disposal == 3)
            {
                _previous ??= new byte[Canvas.Length];
                Array.Copy(Canvas, _previous, Canvas.Length);
            }

            Composite(frame);

            _pendingLeft = frame.Left;
            _pendingTop = frame.Top;
            _pendingWidth = frame.Width;
            _pendingHeight = frame.Height;
            _pendingDisposal = frame.Disposal;

            return frame.DelayMs;
        }

        /// <summary>当前帧显示完后按处置方式更新画布，供下一帧叠加。</summary>
        private void ApplyPendingDisposal()
        {
            if (_pendingDisposal == 2)
            {
                ClearRect(_pendingLeft, _pendingTop, _pendingWidth, _pendingHeight);
            }
            else if (_pendingDisposal == 3 && _previous is not null)
            {
                Array.Copy(_previous, Canvas, Canvas.Length);
            }
        }

        /// <summary>把一帧按偏移叠加到画布上；透明色索引与越界像素跳过。</summary>
        private void Composite(Frame frame)
        {
            var frameWidth = frame.Width;
            var frameHeight = frame.Height;
            if (frameWidth <= 0 || frameHeight <= 0)
            {
                return;
            }

            // 帧在画布上的可见范围：偏移可能为负或超出右/下边界，逐行裁剪。
            var startX = Math.Max(0, frame.Left);
            var startY = Math.Max(0, frame.Top);
            var endX = Math.Min(_canvasWidth, frame.Left + frameWidth);
            var endY = Math.Min(_canvasHeight, frame.Top + frameHeight);
            if (startX >= endX || startY >= endY)
            {
                return;
            }

            var canvas = Canvas;
            var palette = frame.PaletteBgra;
            var transparentIndex = frame.TransparentIndex;
            var stride = frame.Stride;
            var pixels = frame.Pixels;

            if (frame.Indexed && palette.Length > 0)
            {
                for (var y = startY; y < endY; y++)
                {
                    var sourceRow = (y - frame.Top) * stride;
                    var targetRow = y * _canvasWidth * 4;
                    for (var x = startX; x < endX; x++)
                    {
                        var index = pixels[sourceRow + (x - frame.Left)];
                        if (index == transparentIndex || index >= frame.PaletteCount)
                        {
                            continue;
                        }

                        var color = index * 4;
                        var target = targetRow + x * 4;
                        canvas[target] = palette[color];
                        canvas[target + 1] = palette[color + 1];
                        canvas[target + 2] = palette[color + 2];
                        canvas[target + 3] = 0xFF;
                    }
                }

                return;
            }

            // 非索引帧（少见）：像素已转成 Bgra32，alpha 为 0 的像素视为透明。
            for (var y = startY; y < endY; y++)
            {
                var sourceRow = (y - frame.Top) * stride;
                var targetRow = y * _canvasWidth * 4;
                for (var x = startX; x < endX; x++)
                {
                    var source = sourceRow + (x - frame.Left) * 4;
                    if (pixels[source + 3] == 0)
                    {
                        continue;
                    }

                    var target = targetRow + x * 4;
                    canvas[target] = pixels[source];
                    canvas[target + 1] = pixels[source + 1];
                    canvas[target + 2] = pixels[source + 2];
                    canvas[target + 3] = 0xFF;
                }
            }
        }

        /// <summary>处置方式 2：把这一帧覆盖的区域清成透明，不破坏画布其余部分。</summary>
        private void ClearRect(int left, int top, int width, int height)
        {
            var canvas = Canvas;
            var startX = Math.Max(0, left);
            var startY = Math.Max(0, top);
            var endX = Math.Min(_canvasWidth, left + width);
            var endY = Math.Min(_canvasHeight, top + height);
            for (var y = startY; y < endY; y++)
            {
                var offset = (y * _canvasWidth + startX) * 4;
                Array.Clear(canvas, offset, (endX - startX) * 4);
            }
        }
    }

    /// <summary>按文件头判断是不是 GIF；只看内容，不信任扩展名。</summary>
    internal static bool IsGif(string path)
    {
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[6];
            return stream.Read(header) == 6 &&
                   header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F';
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 读取 GIF 的全部帧数据与延时；不是动图、帧数不足或超限返回 null。
    /// 返回 null 时调用方继续显示静态第一帧。
    /// </summary>
    internal static Data? TryLoad(string path)
    {
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            // GIF 逻辑屏幕尺寸在文件头 6..9 字节（小端 UInt16），画布以它为准。
            Span<byte> header = stackalloc byte[10];
            if (stream.Read(header) < 10 ||
                header[0] != (byte)'G' || header[1] != (byte)'I' || header[2] != (byte)'F')
            {
                return null;
            }

            var canvasWidth = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(6, 2));
            var canvasHeight = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(8, 2));
            stream.Position = 0;

            if (canvasWidth <= 0 || canvasHeight <= 0 ||
                canvasWidth > MaxCanvasSide || canvasHeight > MaxCanvasSide ||
                (long)canvasWidth * canvasHeight > MaxCanvasPixels)
            {
                return null;
            }

            var decoder = new GifBitmapDecoder(
                stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count < 2 ||
                (long)canvasWidth * canvasHeight * decoder.Frames.Count > MaxTotalPixels)
            {
                return null;
            }

            var data = new Data(canvasWidth, canvasHeight);

            foreach (var frame in decoder.Frames)
            {
                var metadata = frame.Metadata as BitmapMetadata;
                var item = new Frame
                {
                    Left = ReadMetadataInt(metadata, "/imgdesc/Left", 0),
                    Top = ReadMetadataInt(metadata, "/imgdesc/Top", 0),
                    Width = frame.PixelWidth,
                    Height = frame.PixelHeight,
                    Disposal = ReadMetadataInt(metadata, "/grctlext/Disposal", 0),
                    TransparentIndex = ReadTransparentIndex(metadata),
                    DelayMs = ReadDelay(frame)
                };

                var palette = frame.Palette?.Colors;
                if (frame.Format == PixelFormats.Indexed8 && palette is not null)
                {
                    var stride = (item.Width + 3) & ~3;
                    var indices = new byte[stride * item.Height];
                    frame.CopyPixels(indices, stride, 0);

                    var paletteBgra = new byte[palette.Count * 4];
                    for (var i = 0; i < palette.Count; i++)
                    {
                        var color = palette[i];
                        var offset = i * 4;
                        paletteBgra[offset] = color.B;
                        paletteBgra[offset + 1] = color.G;
                        paletteBgra[offset + 2] = color.R;
                        paletteBgra[offset + 3] = 0xFF;
                    }

                    item.Indexed = true;
                    item.Pixels = indices;
                    item.Stride = stride;
                    item.PaletteBgra = paletteBgra;
                    item.PaletteCount = palette.Count;
                }
                else
                {
                    var width = Math.Max(1, item.Width);
                    var height = Math.Max(1, item.Height);
                    var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                    var pixels = new byte[width * height * 4];
                    converted.CopyPixels(pixels, width * 4, 0);

                    item.Indexed = false;
                    item.Pixels = pixels;
                    item.Stride = width * 4;
                }

                data.AddFrame(item);
            }

            return data;
        }
        catch (Exception ex)
        {
            // 解码失败就按静态图处理，不打断预览窗本身。
            Log.Warn($"GIF 动图解码失败：{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>有透明标记时返回透明色索引，否则返回 -1。</summary>
    private static int ReadTransparentIndex(BitmapMetadata? metadata)
    {
        if (metadata is null)
        {
            return -1;
        }

        try
        {
            if (metadata.GetQuery("/grctlext/TransparencyFlag") is bool flag && flag &&
                metadata.GetQuery("/grctlext/TransparentColorIndex") is { } value)
            {
                return Convert.ToInt32(value);
            }
        }
        catch
        {
            // 一些 GIF 没有图形控制扩展，读不到元数据。
        }

        return -1;
    }

    private static int ReadMetadataInt(BitmapMetadata? metadata, string query, int fallback)
    {
        if (metadata is null)
        {
            return fallback;
        }

        try
        {
            if (metadata.GetQuery(query) is { } value)
            {
                return Convert.ToInt32(value);
            }
        }
        catch
        {
            // 缺失的元数据按默认值处理。
        }

        return fallback;
    }

    /// <summary>读取 /grctlext/Delay（单位 1/100 秒）；缺失或过小按浏览器习惯当 100ms。</summary>
    private static int ReadDelay(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata &&
                metadata.GetQuery("/grctlext/Delay") is { } value)
            {
                var hundredths = Convert.ToInt32(value);
                var ms = hundredths * 10;
                if (ms < 20)
                {
                    return DefaultDelayMs;
                }

                return Math.Min(ms, MaxDelayMs);
            }
        }
        catch
        {
            // 部分 GIF 没有图形控制扩展，读不到元数据。
        }

        return DefaultDelayMs;
    }
}
