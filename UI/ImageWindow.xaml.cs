using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 图片预览：按原始像素显示，Ctrl + 滚轮缩放，拖动平移。
/// 只读源文件或本程序的图片缓存，不做任何写操作。
/// </summary>
public partial class ImageWindow : Window
{
    private const double SlideInOffset = 36;

    /// <summary>缩放到比像素还小很多没有意义；上限留给超大图在窗口里放大看细节。</summary>
    private const double MinZoom = 0.02;
    private const double MaxZoom = 8.0;

    /// <summary>拖动时至少保留这么多像素的图片在视口里，避免把图拖丢。</summary>
    private const double KeepVisible = 40;

    /// <summary>同时最多解码两张，避免连开多个预览时一次性申请大块像素内存。</summary>
    private static readonly SemaphoreSlim DecodeGate = new(2, 2);

    private readonly string _path;
    private readonly string _title;
    private readonly Func<string>? _titleProvider;
    private readonly DateTime _shownAt = DateTime.UtcNow;

    private BitmapSource? _source;
    private WriteableBitmap? _gifBitmap;
    private int _imageWidth;
    private int _imageHeight;
    private double _fitZoom = 1;
    private double _zoom = 1;
    private bool _fitPending = true;
    private bool _closing;
    private bool _closed;

    private LoadState _state = LoadState.Loading;

    /// <summary>GIF 动图流式合成状态；静态图或超限时保持 null。</summary>
    private GifAnimation.Data? _gif;
    private DispatcherTimer? _gifTimer;

    /// <summary>已解码出可显示的图（静态源或 GIF 画布）。</summary>
    private bool HasImage => _source is not null || _gifBitmap is not null;

    /// <summary>
    /// 是否因为失焦被自动关掉（不是用户点关闭/Esc）。
    /// 缩略图窗口据此决定：预览跟着外面一起退场时，自己也该退场。
    /// </summary>
    internal bool ClosedByDeactivation { get; private set; }

    private bool _panning;
    private Point _panOrigin;
    private Vector _panStart;

    private enum LoadState
    {
        Loading,
        Ready,
        Failed
    }

    /// <summary>
    /// owner 是打开预览的窗口。设成 Owner 后，预览始终压在它上方，
    /// 并随它一起关闭，不用再手动维护多层级窗口的置顶关系。
    /// </summary>
    public ImageWindow(string path, string title, Window? owner = null, Func<string>? titleProvider = null)
    {
        InitializeComponent();

        _path = path;
        _title = title;
        _titleProvider = titleProvider;
        TitleText.Text = title;

        if (owner is { IsVisible: true })
        {
            Owner = owner;
        }

        ApplyLanguage();
        UpdatePinVisual();
        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            _closed = true;
            _gifTimer?.Stop();
            _gifTimer = null;
            _gif = null;
            _gifBitmap = null;
            _source = null;
            L10n.LanguageChanged -= OnLanguageChanged;
        };

        L10n.LanguageChanged += OnLanguageChanged;
        _ = LoadAsync();
    }

    /// <summary>切语言时只刷新标题栏、提示与状态文字，缩放比例保持不变。</summary>
    private void OnLanguageChanged()
    {
        if (_closed)
        {
            return;
        }

        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        Title = L10n.T("window.image");
        // 剪贴板图片条目的标题带尺寸文案，切语言后通过 provider 重新求值；文件图片保持文件名。
        TitleText.Text = _titleProvider?.Invoke() ?? _title;
        PinButton.ToolTip = L10n.T("text.pin");
        CloseButton.ToolTip = L10n.T("text.close");
        HintText.Text = L10n.T("image.hint");
        UpdateChrome();
    }

    private bool IsWebp =>
        string.Equals(Path.GetExtension(_path), ".webp", StringComparison.OrdinalIgnoreCase);

    private void UpdateChrome()
    {
        Message.Text = _state switch
        {
            LoadState.Failed => IsWebp ? L10n.T("image.loadFailedWebp") : L10n.T("image.loadFailed"),
            LoadState.Loading => L10n.T("image.loading"),
            _ => string.Empty
        };

        Message.Visibility = _state == LoadState.Ready ? Visibility.Collapsed : Visibility.Visible;
        Picture.Visibility = _state == LoadState.Ready ? Visibility.Visible : Visibility.Collapsed;
        HintText.Visibility = _state == LoadState.Failed ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatusText();
    }

    /// <summary>右下角显示加载后的像素尺寸与缩放百分比；缩放时只更新这里。</summary>
    private void UpdateStatusText()
    {
        if (_state != LoadState.Ready || !HasImage)
        {
            StatusText.Visibility = Visibility.Collapsed;
            return;
        }

        StatusText.Visibility = Visibility.Visible;
        StatusText.Text = L10n.F("image.status", _imageWidth, _imageHeight,
            (int)Math.Round(_zoom * 100));
    }

    /// <summary>
    /// 后台解码。上限比缩略图大得多，保证放大后仍有细节；
    /// 大图只按最长边缩小，极端长条图也不会解出上亿像素。
    /// </summary>
    private async Task LoadAsync()
    {
        var dispatcher = Dispatcher;
        BitmapSource? source = null;
        GifAnimation.Data? gif = null;
        try
        {
            await DecodeGate.WaitAsync();
            try
            {
                var maxSide = PerformanceMode.Enabled ? 2048 : 4096;
                source = await Task.Run(() =>
                {
                    var ok = FilePreview.TryDecode(_path, maxSide, out var bitmap, 64L * 1024 * 1024);
                    if (!ok)
                    {
                        return null;
                    }

                    // 动图解码比较重，和静态第一帧一起放到后台。低性能模式只留静态帧。
                    if (!PerformanceMode.Enabled && GifAnimation.IsGif(_path))
                    {
                        gif = GifAnimation.TryLoad(_path);
                    }

                    return (BitmapSource?)bitmap;
                });
            }
            finally
            {
                DecodeGate.Release();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"图片预览解码失败：{ex.GetType().Name}: {ex.Message}");
        }

        _ = dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closed)
            {
                return;
            }

            if (source is null)
            {
                _state = LoadState.Failed;
                UpdateChrome();
                return;
            }

            _state = LoadState.Ready;

            if (gif is not null && !PerformanceMode.Enabled)
            {
                // 流式播放：只建一块可复用画布位图，之后每帧合成完直接写进去。
                _imageWidth = gif.Width;
                _imageHeight = gif.Height;
                _gif = gif;
                _gifBitmap = new WriteableBitmap(
                    gif.Width, gif.Height, 96, 96, PixelFormats.Bgra32, null);
                _gif.Reset();
                var firstDelay = _gif.Advance();
                PushGifFrame();

                // 画布位图已包含第一帧，静态解码结果释放掉省一份像素内存。
                _source = null;
                // 元素尺寸统一由 TryFit 按视口计算，这里只负责挂上画布位图。
                Picture.Source = _gifBitmap;
                UpdateChrome();
                TryFit();
                StartGifPlayback(firstDelay);
                return;
            }

            _source = source;
            _imageWidth = source.PixelWidth;
            _imageHeight = source.PixelHeight;

            // 元素尺寸不按像素数直接铺开：那会让子元素远大于视口，
            // WPF 会按父容器给它加一层布局裁剪，而裁剪矩形又会被 RenderTransform 一起缩放，
            // 结果只能看到中间一块（视口尺寸 × 缩放比例）。尺寸交给 TryFit 按视口算。
            Picture.Source = source;
            UpdateChrome();
            TryFit();
        }));
    }

    /// <summary>把合成好的当前帧写进可复用位图。</summary>
    private void PushGifFrame()
    {
        if (_gif is null || _gifBitmap is null)
        {
            return;
        }

        _gifBitmap.WritePixels(
            new Int32Rect(0, 0, _gif.Width, _gif.Height),
            _gif.Canvas,
            _gif.Stride,
            0);
    }

    /// <summary>GIF 动图按每帧延时循环播放；关闭窗口时由 Closed 停表并释放。</summary>
    private void StartGifPlayback(int firstDelay)
    {
        if (_gif is null || _gifBitmap is null || _gif.FrameCount < 2)
        {
            return;
        }

        _gifTimer = new DispatcherTimer();
        _gifTimer.Tick += (_, _) => AdvanceGifFrame();
        ScheduleNextGifFrame(firstDelay);
    }

    private void ScheduleNextGifFrame(int delay)
    {
        if (_gifTimer is null)
        {
            return;
        }

        _gifTimer.Interval = TimeSpan.FromMilliseconds(delay);
        _gifTimer.Start();
    }

    private void AdvanceGifFrame()
    {
        if (_gif is null || _gifBitmap is null || _gifTimer is null)
        {
            return;
        }

        _gifTimer.Stop();
        var delay = _gif.Advance();
        PushGifFrame();
        ScheduleNextGifFrame(delay);
    }

    /// <summary>
    /// 首次适配：按视口算出布局缩放，把显示比例设成"刚好放下"。
    /// 拖动过缩放（Ctrl + 滚轮）后不再自动重算，双击才回到这一步。
    /// </summary>
    private void TryFit()
    {
        if (!_fitPending || !HasImage)
        {
            return;
        }

        if (!UpdateLayoutScale())
        {
            return;
        }

        _fitPending = false;
        _zoom = _fitZoom;
        ApplyZoomScale();
    }

    /// <summary>
    /// 按视口重新计算元素的布局尺寸：始终不超过视口，避免超大子元素被 WPF 的布局裁剪
    /// 按缩放比例二次裁切（表现就是只看到图片中间一小块）。
    /// 同时归一化图片自带的 DPI 元数据：1 个像素对应多少 DIP 完全由这里决定。
    /// 返回 false 表示视口或图片尺寸还不可用。
    /// </summary>
    private bool UpdateLayoutScale()
    {
        if (_imageWidth <= 0 || _imageHeight <= 0)
        {
            return false;
        }

        var width = Viewport.ActualWidth;
        var height = Viewport.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        // 留一点边距，图片贴着窗口边缘时看不出是否已经完整显示。
        const double margin = 12;
        var availableWidth = Math.Max(1, width - margin * 2);
        var availableHeight = Math.Max(1, height - margin * 2);

        _fitZoom = Math.Min(1, Math.Min(availableWidth / _imageWidth, availableHeight / _imageHeight));
        Picture.Width = _imageWidth * _fitZoom;
        Picture.Height = _imageHeight * _fitZoom;
        return true;
    }

    /// <summary>
    /// 把 <see cref="_zoom"/> 落到变换上。缩放相对的是元素布局尺寸，
    /// 所以实际倍率要除以布局缩放；这样画面上图片的大小只由像素尺寸和 _zoom 决定。
    /// </summary>
    private void ApplyZoomScale()
    {
        var scale = _fitZoom > 0 ? _zoom / _fitZoom : 1;
        Zoom.ScaleX = scale;
        Zoom.ScaleY = scale;
        ClampPan();
        UpdateStatusText();
    }

    /// <summary>
    /// 设置缩放比例。给了锚点时，让锚点下的像素在缩放前后保持不动，
    /// 这样 Ctrl + 滚轮才是"围绕鼠标缩放"而不是永远围着窗口中心跳。
    /// </summary>
    private void ApplyZoom(double zoom, Point? anchor)
    {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);

        var center = new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2);
        var focus = anchor ?? center;
        var ratio = zoom / _zoom;

        Pan.X = (focus.X - center.X) * (1 - ratio) + Pan.X * ratio;
        Pan.Y = (focus.Y - center.Y) * (1 - ratio) + Pan.Y * ratio;

        _zoom = zoom;
        ApplyZoomScale();
    }

    /// <summary>把平移量限制在“图片至少留一部分在视口里”的范围内。</summary>
    private void ClampPan()
    {
        var viewportWidth = Viewport.ActualWidth;
        var viewportHeight = Viewport.ActualHeight;
        if (viewportWidth <= 0 || viewportHeight <= 0 || _imageWidth <= 0)
        {
            return;
        }

        // 图片以视口中心为基准缩放和位移，边缘坐标 = 中心 + Pan ± 缩放后尺寸的一半。
        // 画面上的尺寸只由像素尺寸与 _zoom 决定（元素布局尺寸已按布局缩放折算）。
        var halfWidth = _imageWidth * _zoom / 2;
        var halfHeight = _imageHeight * _zoom / 2;

        var maxX = viewportWidth / 2 + halfWidth - KeepVisible;
        var minX = KeepVisible - viewportWidth / 2 - halfWidth;
        var maxY = viewportHeight / 2 + halfHeight - KeepVisible;
        var minY = KeepVisible - viewportHeight / 2 - halfHeight;

        Pan.X = Math.Clamp(Pan.X, minX, maxX);
        Pan.Y = Math.Clamp(Pan.Y, minY, maxY);
    }

    private void ResetFit()
    {
        if (!HasImage)
        {
            return;
        }

        // 双击是"还原"，除了缩放比例，平移量也要归零，否则图片会带着旧偏移回到适配大小。
        Pan.X = 0;
        Pan.Y = 0;
        _fitPending = true;
        TryFit();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (PerformanceMode.Enabled || !AnimationHelper.AnimationsEnabled)
        {
            RootShift.X = 0;
            Root.Opacity = 1;
            TryFit();
            return;
        }

        RootShift.X = SlideInOffset;
        Root.Opacity = 0;

        var slide = new DoubleAnimation(SlideInOffset, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        slide.Smooth();
        slide.Completed += (_, _) =>
        {
            RootShift.BeginAnimation(TranslateTransform.XProperty, null);
            RootShift.X = 0;
        };

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
        fade.Smooth();
        fade.Completed += (_, _) =>
        {
            Root.BeginAnimation(OpacityProperty, null);
            Root.Opacity = 1;
        };

        RootShift.BeginAnimation(TranslateTransform.XProperty, slide);
        Root.BeginAnimation(OpacityProperty, fade);

        // 解码可能比窗口先完成，这里补一次适配。
        TryFit();
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        UpdatePinVisual();
    }

    private void UpdatePinVisual()
    {
        if (Topmost)
        {
            PinIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
            PinIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
        }
        else
        {
            PinIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextSecondaryBrush");
            PinIcon.Fill = null;
        }
    }

    /// <summary>非置顶时，点击窗口外（窗口失活）自动退场。</summary>
    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (Topmost || _closing || _closed)
        {
            return;
        }

        // 显示瞬间可能因父窗口让位而短暂失活，200ms 内不关，避免"一闪就没"和 Close 重入。
        if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 200)
        {
            return;
        }

        ClosedByDeactivation = true;
        RequestClose();
    }

    private void RequestClose()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsVisible)
            {
                Close();
            }
        }));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => RequestClose();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            RequestClose();
            e.Handled = true;
        }
    }

    /// <summary>Ctrl + 滚轮缩放；不按 Ctrl 或鼠标不在图片区域时交给默认处理，避免误触。</summary>
    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!HasImage ||
            !Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ||
            !Viewport.IsMouseOver)
        {
            return;
        }

        var factor = e.Delta > 0 ? 1.15 : 1 / 1.15;
        ApplyZoom(_zoom * factor, e.GetPosition(Viewport));
        e.Handled = true;
    }

    /// <summary>窗口拉伸后重新夹一次平移量；首次适配还没完成就先补上。</summary>
    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            TryFit();
            return;
        }

        // 已经显示过图片：只重新算布局缩放，画面上的显示尺寸保持不变。
        UpdateLayoutScale();
        ApplyZoomScale();
    }

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!HasImage)
        {
            return;
        }

        // 双击回到适配窗口，方便把拖远或放大的图找回来。
        if (e.ClickCount == 2)
        {
            ResetFit();
            e.Handled = true;
            return;
        }

        _panning = true;
        _panOrigin = e.GetPosition(Viewport);
        _panStart = new Vector(Pan.X, Pan.Y);
        Viewport.CaptureMouse();
        Viewport.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_panning)
        {
            return;
        }

        var current = e.GetPosition(Viewport);
        Pan.X = _panStart.X + (current.X - _panOrigin.X);
        Pan.Y = _panStart.Y + (current.Y - _panOrigin.Y);
        ClampPan();
    }

    private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_panning)
        {
            return;
        }

        _panning = false;
        Viewport.ReleaseMouseCapture();
        Viewport.Cursor = Cursors.Hand;
    }

    /// <summary>捕获被系统或别的窗口拿走时复位平移状态，避免光标卡在拖动样式。</summary>
    private void Viewport_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_panning)
        {
            return;
        }

        _panning = false;
        Viewport.Cursor = Cursors.Hand;
    }
}
