using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MaiCopy.UI;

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

    public TextWindow(string title, string text)
    {
        InitializeComponent();

        var shortTitle = title.Length > 60 ? title[..60] + "…" : title;
        Title = "MaiCopy · " + shortTitle;
        TitleText.Text = title;
        TextView.Text = text;

        if (text.Length > WrapLimit)
        {
            TextView.TextWrapping = TextWrapping.NoWrap;
            TextView.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            ViewerHint.Text = "文本较长，已关闭自动换行以保证打开速度；复制、框选不受影响。";
            ViewerHint.Visibility = Visibility.Visible;
        }

        Loaded += OnLoaded;
        UpdatePinVisual();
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
        slide.Completed += (_, _) =>
        {
            RootShift.BeginAnimation(TranslateTransform.XProperty, null);
            RootShift.X = 0;
        };

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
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
