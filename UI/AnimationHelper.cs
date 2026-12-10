using System.Windows.Media.Animation;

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

    /// <summary>让动画跟随显示器刷新率，而不是封顶 60fps。</summary>
    public static T Smooth<T>(this T animation, int frameRate = FrameRate) where T : AnimationTimeline
    {
        Timeline.SetDesiredFrameRate(animation, frameRate);
        return animation;
    }
}
