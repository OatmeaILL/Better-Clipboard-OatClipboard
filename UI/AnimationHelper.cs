using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 动画帧率统一入口。
///
/// WPF 的时间线动画默认不指定帧率（DesiredFrameRate 为 null，交给系统控制），
/// 实测在 180Hz 屏上也是封顶 60fps，入场、退场、切页这些短动画会明显不够顺。
/// 给时间线一个高于屏幕刷新率的上限后，WPF 会按显示器实际刷新率逐帧驱动。
///
/// 只对走时间线的动画有效。滚轮滚动是定时器自己改偏移量，不经过时间线，
/// 而且不能改用 CompositionTarget.Rendering——在渲染回调里改滚动位置会触发渲染重入。
/// </summary>
internal static class AnimationHelper
{
    /// <summary>
    /// 给动画设定的帧率上限。取 240 是为了覆盖常见高刷屏，
    /// 实际渲染仍受显示器刷新率约束，60Hz 屏上不会因此多画。
    /// </summary>
    public const int FrameRate = 240;

    /// <summary>
    /// 退场用的帧率。窗口整体淡出在不透明窗口上走分层窗口，
    /// 追满刷新率会让 alpha 更新和 DWM 合成对不齐，隐藏后可能残留旧表面；
    /// 120 是既能看出比 60 顺、又不会和合成错位的折中值。
    /// </summary>
    public const int ExitFrameRate = 120;

    /// <summary>
    /// 系统"动画效果"开关（设置 → 辅助功能 → 视觉效果）。
    /// 关闭时所有时间线动画直接到位——Win+V 面板也是这么做的：
    /// 尊重辅助功能设置，而不是强行播自己的动画。
    /// </summary>
    public static bool AnimationsEnabled => SystemParameters.ClientAreaAnimation;

    /// <summary>
    /// 低性能模式下的帧率上限。高刷屏上逐帧重绘的代价不小，
    /// 锁到 60 帧后动画仍然流畅，但渲染次数砍掉一半以上。
    /// </summary>
    public const int LowPerfFrameRate = 60;

    /// <summary>让动画跟随显示器刷新率，而不是封顶 60fps；系统关闭动画时直接零时长。</summary>
    public static T Smooth<T>(this T animation, int frameRate = FrameRate) where T : AnimationTimeline
    {
        if (!AnimationsEnabled)
        {
            // 时长归零：属性立即到位，Completed 仍会触发，调用方的复位逻辑不受影响。
            animation.Duration = TimeSpan.Zero;
            return animation;
        }

        var rate = PerformanceMode.Enabled ? Math.Min(frameRate, LowPerfFrameRate) : frameRate;
        Timeline.SetDesiredFrameRate(animation, rate);
        return animation;
    }

    /// <summary>
    /// 子窗口统一入场：内容从右侧 <paramref name="offset"/> 处滑入 260ms 并淡入 200ms。
    /// 低性能模式或系统关闭动画时直接落到最终状态。
    /// <paramref name="fadeTarget"/> 传内容根节点即可；设置窗传窗口本身，
    /// 使底色和系统阴影一起淡入，避免先弹出一个空窗口。
    /// </summary>
    public static void PlaySlideIn(TranslateTransform shift, UIElement fadeTarget, double offset)
    {
        if (PerformanceMode.Enabled || !AnimationsEnabled)
        {
            shift.X = 0;
            fadeTarget.Opacity = 1;
            return;
        }

        shift.X = offset;
        fadeTarget.Opacity = 0;

        var slide = new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        slide.Smooth();
        slide.Completed += (_, _) =>
        {
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            shift.X = 0;
        };

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
        fade.Smooth();
        fade.Completed += (_, _) =>
        {
            fadeTarget.BeginAnimation(UIElement.OpacityProperty, null);
            fadeTarget.Opacity = 1;
        };

        shift.BeginAnimation(TranslateTransform.XProperty, slide);
        fadeTarget.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
