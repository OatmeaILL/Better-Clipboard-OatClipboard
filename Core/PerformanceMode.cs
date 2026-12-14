namespace OatClipboard.Core;

/// <summary>
/// 低性能模式开关的运行期状态。开启后：
/// 1. 滚轮不做缓动，直接跳到目标位置；
/// 2. 面板进出场不做动画与缩略图预取；
/// 3. 滚动过程中推迟解码缩略图，停下后补上。
/// 用静态字段而不是每次都读设置，是因为缩略图加载在后台线程、拿不到窗口的 Settings。
/// </summary>
internal static class PerformanceMode
{
    public static bool Enabled { get; set; }
}
