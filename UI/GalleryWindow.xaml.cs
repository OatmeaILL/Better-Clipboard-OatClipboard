using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 带路径条目的缩略图预览：默认只加载前一批，点省略号再加载下一批。
/// 全程只读源文件，缩略图在后台解码，双击才用系统默认程序打开。
/// </summary>
public partial class GalleryWindow : Window
{
    private const double SlideInOffset = 36;
    private const int TileImageSide = 160;

    /// <summary>同时最多解码 3 张，避免一批几十张把磁盘打满。</summary>
    private static readonly SemaphoreSlim DecodeGate = new(3, 3);

    private readonly ClipboardEntry _entry;
    private readonly int _batchSize;
    private int _shown;
    private Border? _moreTile;
    private bool _closed;

    /// <summary>已经在关闭流程中，避免再次 Close 抛"窗口关闭期间无法..."。</summary>
    private bool _closing;

    private readonly DateTime _shownAt = DateTime.UtcNow;

    public GalleryWindow(ClipboardEntry entry, int batchSize)
    {
        InitializeComponent();

        _entry = entry;
        _batchSize = Math.Clamp(batchSize, 1, 200);

        ApplyLanguage();
        TitleText.Text = entry.Title;

        Loaded += OnLoaded;
        Closed += (_, _) => _closed = true;
        UpdatePinVisual();
        LoadNextBatch();
    }

    /// <summary>按当前语言设置标题栏与两个按钮的提示。</summary>
    private void ApplyLanguage()
    {
        Title = L10n.T("app.title") + " · " + _entry.Title;
        PinButton.ToolTip = L10n.T("text.pin");
        CloseButton.ToolTip = L10n.T("text.close");
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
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
    }

    private void LoadNextBatch()
    {
        if (_entry.Files is not { Count: > 0 } files)
        {
            StatusText.Text = L10n.T("gallery.noFiles");
            return;
        }

        if (_moreTile is not null)
        {
            Host.Children.Remove(_moreTile);
            _moreTile = null;
        }

        var end = Math.Min(files.Count, _shown + _batchSize);
        for (var index = _shown; index < end; index++)
        {
            Host.Children.Add(CreateTile(files[index]));
        }

        _shown = end;

        if (_shown < files.Count)
        {
            _moreTile = CreateMoreTile(files.Count - _shown);
            Host.Children.Add(_moreTile);
        }

        StatusText.Text = L10n.F("gallery.status", _shown, files.Count);
    }

    private Border CreateTile(string path)
    {
        var card = new Border
        {
            Width = 104,
            Height = 124,
            Margin = new Thickness(0, 0, 8, 8),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("ThumbBgBrush"),
            ToolTip = path
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(92) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var image = new Image
        {
            Stretch = Stretch.UniformToFill,
            Margin = new Thickness(6, 6, 6, 0)
        };
        Grid.SetRow(image, 0);
        grid.Children.Add(image);

        var exists = File.Exists(path) || Directory.Exists(path);
        var name = new TextBlock
        {
            Text = exists ? Path.GetFileName(path) : Path.GetFileName(path) + L10n.T("gallery.missing"),
            FontSize = 10,
            Margin = new Thickness(6, 2, 6, 4),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource(exists ? "TextSecondaryBrush" : "DangerBrush")
        };
        Grid.SetRow(name, 1);
        grid.Children.Add(name);

        card.Child = grid;
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                OpenPath(path);
            }
        };

        LoadTileImage(image, path);
        return card;
    }

    private Border CreateMoreTile(int remaining)
    {
        var card = new Border
        {
            Width = 104,
            Height = 124,
            Margin = new Thickness(0, 0, 8, 8),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("ThumbBgBrush"),
            Cursor = Cursors.Hand,
            ToolTip = L10n.F("gallery.moreTip", remaining)
        };

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        stack.Children.Add(new TextBlock
        {
            Text = "…",
            FontSize = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = (Brush)FindResource("TextSecondaryBrush")
        });

        stack.Children.Add(new TextBlock
        {
            Text = L10n.F("gallery.remaining", remaining),
            FontSize = 10,
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = (Brush)FindResource("TextTertiaryBrush")
        });

        card.Child = stack;
        card.MouseLeftButtonUp += (_, _) => LoadNextBatch();
        return card;
    }

    /// <summary>
    /// 后台解码缩略图。解码完成后必须显式切回窗口所属的调度器，
    /// 不能依赖 await 捕获的同步上下文——上下文缺失时继续在线程池上跑，
    /// 任何 UI 操作都会抛"调用线程无法访问此对象"。
    /// </summary>
    private async void LoadTileImage(Image target, string path)
    {
        var isDirectory = Directory.Exists(path);
        if (isDirectory || !FilePreview.CanPreview(path))
        {
            ShowIcon(target, path, isDirectory);
            return;
        }

        var dispatcher = Dispatcher;
        BitmapSource? source = null;
        try
        {
            await DecodeGate.WaitAsync();
            try
            {
                source = await Task.Run(() => FilePreview.TryDecode(path, TileImageSide, out var bitmap)
                    ? bitmap
                    : null);
            }
            finally
            {
                DecodeGate.Release();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"预览解码失败：{path} | {ex.Message}");
        }

        _ = dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closed)
            {
                return;
            }

            if (source is not null)
            {
                target.Source = source;
            }
            else
            {
                ShowIcon(target, path, false);
            }
        }));
    }

    private void ShowIcon(Image target, string path, bool isDirectory)
    {
        // 预览里图标会铺到接近缩略图的尺寸，用 256px 大图标，别再拿 16px 小图标去放大。
        target.Source = FileIconConverter.GetLargeIcon(path, isDirectory);
        target.Stretch = Stretch.Uniform;
        target.Margin = new Thickness(22, 18, 22, 6);
    }

    private static void OpenPath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Log.Info($"已用系统默认方式打开：{path}");
        }
        catch (Exception ex)
        {
            Log.Error("打开文件失败", ex);
        }
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        UpdatePinVisual();
    }

    private void UpdatePinVisual()
    {
        var key = Topmost ? "AccentBrush" : "TextSecondaryBrush";
        if (FindResource(key) is Brush brush)
        {
            PinIcon.Stroke = brush;
            PinIcon.Fill = Topmost ? brush : null;
        }
    }

    /// <summary>非置顶时，点击窗口外（窗口失活）自动退场。</summary>
    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (Topmost || _closing || _closed)
        {
            return;
        }

        // 显示瞬间可能因主面板让位而短暂失活，200ms 内不关，避免"一闪就没"和 Close 重入。
        if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 200)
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

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
