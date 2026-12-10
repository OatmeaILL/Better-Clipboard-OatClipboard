using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 把缩略图路径变成图像。带缓存，并且用 OnLoad 读完后立刻释放文件句柄。
/// 缓存按先进先出淘汰，不会一次性清空——滚动时突然全部重新解码就是卡顿的来源。
/// </summary>
public sealed class ThumbnailConverter : IValueConverter
{
    private const int CacheLimit = 512;

    private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> Order = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string path && !string.IsNullOrEmpty(path) ? Load(path) : null;

    /// <summary>取缩略图，命中缓存直接返回。可在任意线程调用。</summary>
    public static ImageSource? Load(string path)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var cached))
            {
                return cached;
            }
        }

        ImageSource? image = null;
        try
        {
            if (File.Exists(path))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                image = bitmap;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"缩略图加载失败：{path} | {ex.Message}");
        }

        if (image is null)
        {
            return null;
        }

        lock (Cache)
        {
            if (Cache.ContainsKey(path))
            {
                return Cache[path];
            }

            Cache[path] = image;
            Order.Enqueue(path);

            while (Order.Count > CacheLimit)
            {
                var oldest = Order.Dequeue();
                Cache.Remove(oldest);
            }
        }

        return image;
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

                Load(path);
            });
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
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

    private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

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
        var isDirectory = knownIsDirectory ??
                          (Directory.Exists(path) || (string.IsNullOrEmpty(extension) && !File.Exists(path)));
        var key = isDirectory ? DirectoryKey : extension;

        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached))
            {
                return cached;
            }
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

        lock (Cache)
        {
            if (Cache.Count >= CacheLimit)
            {
                Cache.Clear();
            }

            if (icon is not null)
            {
                Cache[key] = icon;
            }
        }

        return icon;
    }

    /// <summary>
    /// 取文件/文件夹的大图标（256px）。预览窗口把图标拉到接近缩略图大小，
    /// 16px 小图标会被放糊，这里直接向 Shell 要 256 的图像。
    /// </summary>
    public static ImageSource? GetLargeIcon(string path, bool? knownIsDirectory)
    {
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item);
            if (item is IShellItemImageFactory factory)
            {
                var flags = SIIGBF.IconOnly | SIIGBF.BiggerSizeOk;
                var hr = factory.GetImage(new ShellSize { cx = 256, cy = 256 }, flags, out var bitmapHandle);
                if (hr == 0 && bitmapHandle != IntPtr.Zero)
                {
                    try
                    {
                        var source = Imaging.CreateBitmapSourceFromHBitmap(
                            bitmapHandle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        source.Freeze();
                        return source;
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

        return GetIcon(path, knownIsDirectory);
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

        return local.ToString("MM-dd HH:mm");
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
