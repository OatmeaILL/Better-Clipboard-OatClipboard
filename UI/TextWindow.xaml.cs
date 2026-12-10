using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

    private double _fontSize = 12.5;
    private string _shortTitle = string.Empty;

    /// <summary>已经在关闭流程中，避免再次 Close 抛"窗口关闭期间无法..."。</summary>
    private bool _closing;

    private readonly DateTime _shownAt = DateTime.UtcNow;

    public TextWindow(string title, string text)
    {
        InitializeComponent();

        _shortTitle = title.Length > 60 ? title[..60] + "…" : title;
        TitleText.Text = title;
        TextView.Text = text;

        if (text.Length > WrapLimit)
        {
            TextView.TextWrapping = TextWrapping.NoWrap;
            TextView.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            ViewerHint.Text = L10n.T("text.wrapHint");
            ViewerHint.Visibility = Visibility.Visible;
        }

        ApplyLanguage();
        Loaded += OnLoaded;
        UpdatePinVisual();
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
        if (FindResource(key) is Brush brush)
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
