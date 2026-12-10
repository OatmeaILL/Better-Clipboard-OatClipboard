using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;

namespace OatClipboard.Tray;

/// <summary>托盘图标用代码绘制，不依赖外部资源文件。</summary>
internal static class TrayIconFactory
{
    public static Drawing.Icon Create()
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using var graphics = Drawing.Graphics.FromImage(bitmap);
        graphics.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
        graphics.Clear(Drawing.Color.Transparent);

        using (var badge = RoundedRectangle(new Drawing.RectangleF(2, 2, 28, 28), 8))
        using (var accent = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x00, 0x67, 0xC0)))
        {
            graphics.FillPath(accent, badge);
        }

        // 剪切板主体
        using (var board = RoundedRectangle(new Drawing.RectangleF(9, 8, 14, 18), 2.5f))
        using (var white = new Drawing.SolidBrush(Drawing.Color.White))
        {
            graphics.FillPath(white, board);
        }

        // 顶部夹子
        using (var clip = RoundedRectangle(new Drawing.RectangleF(12.5f, 5.5f, 7, 5), 1.8f))
        using (var accentPen = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x00, 0x67, 0xC0)))
        {
            graphics.FillPath(accentPen, clip);
        }

        using (var line = new Drawing.Pen(Drawing.Color.FromArgb(0x00, 0x67, 0xC0), 1.5f))
        {
            graphics.DrawLine(line, 12f, 15f, 20f, 15f);
            graphics.DrawLine(line, 12f, 18.5f, 20f, 18.5f);
            graphics.DrawLine(line, 12f, 22f, 17f, 22f);
        }

        var handle = bitmap.GetHicon();
        try
        {
            return (Drawing.Icon)Drawing.Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static Drawing2D.GraphicsPath RoundedRectangle(Drawing.RectangleF rectangle, float radius)
    {
        var path = new Drawing2D.GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(rectangle.X, rectangle.Y, diameter, diameter, 180, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Y, diameter, diameter, 270, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rectangle.X, rectangle.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
