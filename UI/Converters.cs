using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 缩略图缓存与后台解码入口。界面绑定统一用 <see cref="AsyncThumbnail"/>，
/// 不要在这里实现同步转换：图片区滚动时同步解码会阻塞界面线程 10–30ms。
/// 缓存按最近使用淘汰（LRU），不会一次性清空——滚动时突然全部重新解码就是卡顿的来源。
/// 淘汰看的是实际占用字节而不是张数：缩略图最长边 192px、32bpp，一张约 144KB，
/// 旧的"固定 512 张"上限意味着缓存能涨到 70MB 以上。
/// </summary>
public sealed class ThumbnailConverter
{
    /// <summary>缓存占用上限。约 110 张 192px 缩略图，够一屏加滚动缓冲。</summary>
    private const long CacheLimitBytes = 16L * 1024 * 1024;

    private static readonly Dictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>按最近使用排序：头部最旧，尾部最新。命中时把节点移到尾部。</summary>
    private static readonly LinkedList<CacheEntry> Recency = new();
    private static long _cachedBytes;

    private sealed class CacheEntry
    {
        public CacheEntry(string path, ImageSource image, long bytes)
        {
            Path = path;
            Image = image;
            Bytes = bytes;
        }

        public string Path { get; }

        public ImageSource Image { get; }

        public long Bytes { get; }

        public LinkedListNode<CacheEntry>? Node { get; set; }
    }

    /// <summary>标记为最近使用。保留在缓存里的图来回滚动时不会被反复淘汰重解。</summary>
    private static void Touch(CacheEntry entry)
    {
        if (entry.Node is null)
        {
            return;
        }

        Recency.Remove(entry.Node);
        Recency.AddLast(entry.Node);
    }

    /// <summary>取缩略图，命中缓存直接返回。可在任意线程调用。</summary>
    public static ImageSource? Load(string path)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var cached))
            {
                Touch(cached);
                return cached.Image;
            }
        }

        ImageSource? image = null;
        try
        {
            if (File.Exists(path))
            {
                // 用文件流而不是 UriSource：路径里含 '#' 或 '%' 时 Uri 会解析失败（程序可能放在这类目录下）。
                using var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                image = bitmap;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"缩略图加载失败：{Path.GetFileName(path)} | {ex.Message}");
        }

        if (image is null)
        {
            return null;
        }

        var bytes = EstimateBytes(image);

        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var existing))
            {
                Touch(existing);
                return existing.Image;
            }

            var entry = new CacheEntry(path, image, bytes);
            entry.Node = Recency.AddLast(entry);
            Cache[path] = entry;
            _cachedBytes += bytes;

            // 至少留一张，否则刚放进去的那张会被立刻挤掉。
            while (_cachedBytes > CacheLimitBytes && Recency.Count > 1)
            {
                var oldest = Recency.First!;
                Recency.RemoveFirst();
                oldest.Value.Node = null;
                if (Cache.Remove(oldest.Value.Path))
                {
                    _cachedBytes -= oldest.Value.Bytes;
                }
            }
        }

        return image;
    }

    /// <summary>解码后的位图占的是非托管内存，按像素尺寸和位深估算。</summary>
    private static long EstimateBytes(ImageSource image) =>
        image is BitmapSource bitmap
            ? (long)bitmap.PixelWidth * bitmap.PixelHeight * Math.Max(1, bitmap.Format.BitsPerPixel / 8)
            : 0;

    /// <summary>取缓存，不碰磁盘。界面线程用它决定要不要先显示占位。</summary>
    public static bool TryGet(string path, out ImageSource? image)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var cached))
            {
                Touch(cached);
                image = cached.Image;
                return true;
            }

            image = null;
            return false;
        }
    }

    /// <summary>
    /// 让某个路径的缓存失效。缩略图会按条目 id 同名重写（从记录里移除文件后重新生成），
    /// 不失效的话卡片会一直显示旧图，直到程序重启。
    /// </summary>
    public static void Invalidate(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        lock (Cache)
        {
            if (!Cache.TryGetValue(path, out var entry))
            {
                return;
            }

            if (entry.Node is { } node)
            {
                Recency.Remove(node);
            }

            entry.Node = null;
            Cache.Remove(path);
            _cachedBytes -= entry.Bytes;
        }
    }

    private static readonly Dictionary<string, Task<ImageSource?>> Loading =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 异步取缩略图。同一路径的并发请求共用一次解码，
    /// 容器回收时好几张卡片同时绑定同一张图也不会重复解。
    /// </summary>
    public static Task<ImageSource?> LoadAsync(string path)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var cached))
            {
                Touch(cached);
                return Task.FromResult<ImageSource?>(cached.Image);
            }
        }

        lock (Loading)
        {
            if (!Loading.TryGetValue(path, out var task))
            {
                task = Task.Run(() => Load(path));
                Loading[path] = task;
                _ = task.ContinueWith(
                    _ =>
                    {
                        lock (Loading)
                        {
                            Loading.Remove(path);
                        }
                    },
                    TaskScheduler.Default);
            }

            return task;
        }
    }

    /// <summary>后台预热：面板打开时先把缩略图解好，滚动和切换分类时就不用在界面线程解码。</summary>
    public static void Prewarm(IEnumerable<string> paths)
    {
        Parallel.ForEach(
            paths,
            new ParallelOptions { MaxDegreeOfParallelism = 3 },
            path =>
            {
                if (string.IsNullOrEmpty(path))
                {
                    return;
                }

                lock (Cache)
                {
                    if (Cache.ContainsKey(path))
                    {
                        return;
                    }
                }

                // 走 LoadAsync 的 Loading 去重表，避免与界面绑定同时请求同一张图时重复解码。
                try
                {
                    LoadAsync(path).GetAwaiter().GetResult();
                }
                catch
                {
                    // 预热失败不影响主流程，界面绑定会按需重试。
                }
            });
    }
}

/// <summary>
/// 按扩展名取系统小图标，按扩展名缓存，不访问文件内容。
/// 命中缓存时不碰磁盘——列表滚动时每实化一张卡片都会走到这里。
/// </summary>
public sealed class FileIconConverter : IValueConverter
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiSmallIcon = 0x000000001;
    private const uint ShgfiUseFileAttributes = 0x000000010;
    private const uint FileAttributeDirectory = 0x10;
    private const uint FileAttributeNormal = 0x80;
    private const int CacheLimit = 128;
    private const string DirectoryKey = "<dir>";

    /// <summary>大图标缓存上限。256×256×32bpp 约 256KB 一张，48 张约 12MB。</summary>
    private const int LargeCacheLimit = 48;

    private static readonly IconStore SmallIconCache = new(CacheLimit);
    private static readonly IconStore LargeIconCache = new(LargeCacheLimit);

    /// <summary>路径 → 是否目录的缓存：避免同一条目反复实化时每次都做 Directory.Exists/File.Exists。</summary>
    private static readonly Dictionary<string, bool> DirectoryKindCache = new(StringComparer.OrdinalIgnoreCase);
    private const int DirectoryKindCacheLimit = 256;

    /// <summary>按最近使用淘汰的图标缓存，容量满时淘汰最旧的一项而不是整表清空。</summary>
    private sealed class IconStore
    {
        private readonly Dictionary<string, LinkedListNode<(string Key, ImageSource Image)>> _map =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<(string Key, ImageSource Image)> _recency = new();
        private readonly int _limit;

        public IconStore(int limit) => _limit = limit;

        public bool TryGet(string key, out ImageSource image)
        {
            lock (_map)
            {
                if (_map.TryGetValue(key, out var node))
                {
                    _recency.Remove(node);
                    _recency.AddLast(node);
                    image = node.Value.Image;
                    return true;
                }
            }

            image = null!;
            return false;
        }

        public void Set(string key, ImageSource image)
        {
            lock (_map)
            {
                if (_map.TryGetValue(key, out var existing))
                {
                    _recency.Remove(existing);
                    _map.Remove(key);
                }

                var node = _recency.AddLast((key, image));
                _map[key] = node;
                while (_map.Count > _limit && _recency.First is { } oldest)
                {
                    _recency.RemoveFirst();
                    _map.Remove(oldest.Value.Key);
                }
            }
        }
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var (path, knownIsDirectory) = value switch
        {
            FileIconRequest request => (request.Path, request.IsDirectory),
            string text => (text, (bool?)null),
            _ => (null, null)
        };

        return string.IsNullOrEmpty(path) ? null : GetIcon(path, knownIsDirectory);
    }

    /// <summary>取系统小图标。已知是不是目录时完全不用碰磁盘。</summary>
    public static ImageSource? GetIcon(string path, bool? knownIsDirectory)
    {
        var extension = Path.GetExtension(path);

        // 必须在查缓存之前确定类型：带点号的文件夹（如 v1.0）扩展名是".0"，
        // 若先按扩展名命中文件图标，就会把文件夹画成文件。
        // 没有扩展名时只有"确实不存在"才当文件夹，避免无扩展名的文件显示成文件夹。
        bool isDirectory;
        if (knownIsDirectory.HasValue)
        {
            isDirectory = knownIsDirectory.Value;
        }
        else
        {
            // 按路径缓存判断结果，避免同一卡片反复实化、或滚动来回时每次都做磁盘探测。
            lock (DirectoryKindCache)
            {
                if (!DirectoryKindCache.TryGetValue(path, out isDirectory))
                {
                    isDirectory = Directory.Exists(path) ||
                                  (string.IsNullOrEmpty(extension) && !File.Exists(path));
                    if (DirectoryKindCache.Count >= DirectoryKindCacheLimit)
                    {
                        DirectoryKindCache.Clear();
                    }

                    DirectoryKindCache[path] = isDirectory;
                }
            }
        }

        var key = isDirectory ? DirectoryKey : extension;

        if (SmallIconCache.TryGet(key, out var cached))
        {
            return cached;
        }

        ImageSource? icon = null;
        var info = new ShFileInfo();
        var attributes = isDirectory ? FileAttributeDirectory : FileAttributeNormal;
        var flags = ShgfiIcon | ShgfiSmallIcon | ShgfiUseFileAttributes;

        if (SHGetFileInfo(path, attributes, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), flags) != IntPtr.Zero &&
            info.Icon != IntPtr.Zero)
        {
            try
            {
                icon = Imaging.CreateBitmapSourceFromHIcon(
                    info.Icon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                icon.Freeze();
            }
            catch
            {
                icon = null;
            }
            finally
            {
                DestroyIcon(info.Icon);
            }
        }

        if (icon is not null)
        {
            SmallIconCache.Set(key, icon);
        }

        return icon;
    }

    /// <summary>
    /// 取文件/文件夹的大图标（256px）。预览窗口把图标拉到接近缩略图大小，
    /// 16px 小图标会被放糊，这里直接向 Shell 要 256 的图像。
    /// 结果按路径缓存：一张 256×256×32bpp 约 256KB，一批加载几十个不缓存会明显吃内存和 CPU。
    /// </summary>
    public static ImageSource? GetLargeIcon(string path, bool? knownIsDirectory)
    {
        if (LargeIconCache.TryGet(path, out var cached))
        {
            return cached;
        }

        ImageSource? large = null;
        object? item = null;

        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
            if (item is IShellItemImageFactory factory)
            {
                var flags = SIIGBF.IconOnly | SIIGBF.BiggerSizeOk;
                var hr = factory.GetImage(new ShellSize { cx = 256, cy = 256 }, flags, out var bitmapHandle);
                if (hr == 0 && bitmapHandle != IntPtr.Zero)
                {
                    try
                    {
                        large = Imaging.CreateBitmapSourceFromHBitmap(
                            bitmapHandle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        large.Freeze();
                    }
                    finally
                    {
                        DeleteObject(bitmapHandle);
                    }
                }
            }
        }
        catch
        {
            // Shell 拿不到就退回小图标，至少不会崩。
        }
        finally
        {
            // 及时释放 Shell COM 对象，不依赖 GC 终结，翻页浏览大量文件时内存不会堆积。
            if (item is not null)
            {
                try
                {
                    Marshal.FinalReleaseComObject(item);
                }
                catch
                {
                    // 释放失败忽略，不影响图标显示。
                }
            }
        }

        if (large is null)
        {
            return GetIcon(path, knownIsDirectory);
        }

        LargeIconCache.Set(path, large);
        return large;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShellSize
    {
        public int cx;
        public int cy;
    }

    [Flags]
    private enum SIIGBF
    {
        ResizeToFit = 0,
        BiggerSizeOk = 1,
        IconOnly = 4
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(ShellSize size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path,
        IntPtr parent,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object shellItem);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string path,
        uint fileAttributes,
        ref ShFileInfo info,
        uint infoSize,
        uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}

public sealed class RelativeTimeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not DateTime utc)
        {
            return string.Empty;
        }

        var local = utc.ToLocalTime();
        var span = DateTime.Now - local;

        if (span.TotalSeconds < 60)
        {
            return L10n.T("time.justNow");
        }

        if (span.TotalMinutes < 60)
        {
            return L10n.F("time.minutesAgo", (int)span.TotalMinutes);
        }

        if (span.TotalHours < 24)
        {
            return L10n.F("time.hoursAgo", (int)span.TotalHours);
        }

        if (local.Date == DateTime.Today.AddDays(-1))
        {
            return L10n.F("time.yesterday", local.ToString("HH:mm"));
        }

        if (span.TotalDays < 7)
        {
            return L10n.F("time.daysAgo", (int)span.TotalDays);
        }

        // 不是今年的记录带上年份，否则去年的 12-31 和今年的 12-31 看起来一模一样。
        return local.Year == DateTime.Now.Year
            ? local.ToString("MM-dd HH:mm")
            : local.ToString("yyyy-MM-dd HH:mm");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class StringEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// 卡片标题 / 副标题的搜索命中高亮：按 Query 把所有命中片段用强调底色标出。
/// 用附加属性驱动，只在可见卡片上构建 Inlines，不影响折叠日期（容器未实化）。
/// </summary>
public static class SearchHighlight
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(SearchHighlight), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty QueryProperty = DependencyProperty.RegisterAttached(
        "Query", typeof(string), typeof(SearchHighlight), new PropertyMetadata(null, OnChanged));

    public static string GetText(DependencyObject element) => (string?)element.GetValue(TextProperty) ?? string.Empty;

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

    public static string GetQuery(DependencyObject element) => (string?)element.GetValue(QueryProperty) ?? string.Empty;

    public static void SetQuery(DependencyObject element, string? value) => element.SetValue(QueryProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBlock block)
        {
            Rebuild(block);
        }
    }

    private static void Rebuild(TextBlock block)
    {
        var text = GetText(block);
        var query = GetQuery(block);
        block.Inlines.Clear();

        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (string.IsNullOrEmpty(query))
        {
            block.Inlines.Add(new Run(text));
            return;
        }

        var index = 0;
        while (index < text.Length)
        {
            var hit = text.IndexOf(query, index, StringComparison.OrdinalIgnoreCase);
            if (hit < 0)
            {
                break;
            }

            if (hit > index)
            {
                block.Inlines.Add(new Run(text[index..hit]));
            }

            var highlighted = new Run(text.Substring(hit, query.Length));
            highlighted.SetResourceReference(TextElement.BackgroundProperty, "SearchHighlightBrush");
            highlighted.SetResourceReference(TextElement.ForegroundProperty, "SearchHighlightForegroundBrush");
            block.Inlines.Add(highlighted);
            index = hit + query.Length;
        }

        if (index < text.Length)
        {
            block.Inlines.Add(new Run(text[index..]));
        }
    }
}
