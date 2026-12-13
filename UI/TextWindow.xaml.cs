using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OatClipboard.Core;

namespace OatClipboard.UI;

public partial class TextWindow : Window
{
    private const double MinFontSize = 9;
    private const double MaxFontSize = 32;
    private const double SlideInOffset = 36;

    /// <summary>
    /// 超过这个长度就关闭自动换行。TextBox 在自动换行模式下排版 100 万字符要十几秒，
    /// 关掉换行后同样内容只要一秒左右。
    /// </summary>
    private const int WrapLimit = 60000;

    /// <summary>
    /// 单批最多渲染多少字符。40 万字符一次性塞给 TextBox 仍要按秒算，
    /// 分批把每次排版压到零点几秒；点"继续加载"再追加下一批。
    /// </summary>
    private const int ChunkSize = 200000;

    private double _fontSize = 12.5;
    private string _shortTitle = string.Empty;

    /// <summary>完整文本，只在需要追加下一批时读取。</summary>
    private string _fullText = string.Empty;

    /// <summary>已经渲染到文本框里的字符数。</summary>
    private int _shownChars;

    /// <summary>已经在关闭流程中，避免再次 Close 抛"窗口关闭期间无法..."。</summary>
    private bool _closing;

    private readonly DateTime _shownAt = DateTime.UtcNow;

    public TextWindow(string title, string text)
    {
        InitializeComponent();

        _shortTitle = title.Length > 60 ? title[..60] + "…" : title;
        TitleText.Text = title;
        _fullText = text ?? string.Empty;

        if (_fullText.Length > WrapLimit)
        {
            TextView.TextWrapping = TextWrapping.NoWrap;
            TextView.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            ViewerHint.Text = L10n.T("text.wrapHint");
            ViewerHint.Visibility = Visibility.Visible;
        }

        // 换行模式要先定下来再灌文本：20 万字符在自动换行下排版仍要好几秒。
        ShowFirstChunk();

        ApplyLanguage();
        Loaded += OnLoaded;
        UpdatePinVisual();

        // 主面板和设置窗即时换语言，预览窗口也应该跟着换，而不是要用户重新打开。
        L10n.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => L10n.LanguageChanged -= OnLanguageChanged;
    }

    /// <summary>切语言时只刷新窗口文案，内容与字号保持不变。</summary>
    private void OnLanguageChanged()
    {
        ApplyLanguage();

        if (ViewerHint.Visibility == Visibility.Visible)
        {
            ViewerHint.Text = L10n.T("text.wrapHint");
        }

        UpdateLoadMore();
    }

    /// <summary>先渲染第一批，剩下的等用户点"继续加载"。</summary>
    private void ShowFirstChunk()
    {
        _shownChars = Math.Min(_fullText.Length, ChunkSize);
        TextView.Text = _fullText[.._shownChars];
        UpdateLoadMore();
    }

    /// <summary>追加下一批，保持当前滚动位置，不让视图跳到末尾。</summary>
    private void LoadMore_Click(object sender, RoutedEventArgs e)
    {
        if (_shownChars >= _fullText.Length)
        {
            return;
        }

        var end = Math.Min(_fullText.Length, _shownChars + ChunkSize);
        var offset = TextView.VerticalOffset;
        TextView.AppendText(_fullText[_shownChars..end]);
        _shownChars = end;

        // AppendText 会把光标和视图带到末尾；等这一轮排版结束再把滚动位置放回去。
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            TextView.ScrollToVerticalOffset(offset);
        }));

        UpdateLoadMore();
    }

    /// <summary>还有没渲染的内容时显示加载按钮，并把进度写进按钮文字。</summary>
    private void UpdateLoadMore()
    {
        var remaining = _fullText.Length - _shownChars;
        LoadMoreButton.Visibility = remaining > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (remaining > 0)
        {
            LoadMoreButton.Content = L10n.F("text.loadMore", _shownChars, _fullText.Length);
        }
    }

    /// <summary>按当前语言设置标题栏与两个按钮的提示。</summary>
    private void ApplyLanguage()
    {
        Title = L10n.T("app.title") + " · " + _shortTitle;
        PinButton.ToolTip = L10n.T("text.pin");
        CloseButton.ToolTip = L10n.T("text.close");
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 从主窗口右侧平滑滑入，而不是直接跳出来。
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

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        UpdatePinVisual();
    }

    private void UpdatePinVisual()
    {
        var key = Topmost ? "AccentBrush" : "TextSecondaryBrush";
        if (TryFindResource(key) is Brush brush)
        {
            PinIcon.Stroke = brush;
            PinIcon.Fill = Topmost ? brush : null;
        }
    }

    /// <summary>非置顶时，点击窗口外（窗口失活）自动退场。</summary>
    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (Topmost || _closing)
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

    /// <summary>Ctrl + 滚轮放大缩小字号。</summary>
    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            return;
        }

        _fontSize = Math.Clamp(_fontSize + (e.Delta > 0 ? 1 : -1), MinFontSize, MaxFontSize);
        TextView.FontSize = _fontSize;
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
