using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>统一图形控件的设备无关坐标和清晰文本度量。</summary>
internal static class Drawing
{
    internal static readonly Brush Teal = Paint("#008E85");
    internal static readonly Brush Blue = Paint("#266DCA");
    internal static readonly Brush Ink = Paint("#18334E");
    internal static readonly Brush Hint = Paint("#607790");
    internal static readonly Brush Faint = Paint("#DFEBF3");
    internal static readonly Brush Orange = Paint("#D87524");
    internal static readonly Brush Red = Paint("#C24343");
    private static readonly Typeface Typeface = new("Segoe UI, Microsoft YaHei UI");

    /// <summary>冻结只读色刷以避免多窗口跨线程共享问题。</summary>
    internal static Brush Paint(string code)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(code));
        brush.Freeze();
        return brush;
    }

    /// <summary>用当前界面语言选择默认提示。</summary>
    internal static string Local(string zh, string en) =>
        CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;

    /// <summary>所有读数按可用宽度裁切，避免遮盖相邻仪表。</summary>
    internal static void Label(this DrawingContext dc, Visual owner, Point point, string label, double size,
        Brush color, double width = 0, TextAlignment alignment = TextAlignment.Center)
    {
        if (width <= 0) width = Math.Max(1, label.Length * size * 1.5);
        var value = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Typeface, size, color, VisualTreeHelper.GetDpi(owner).PixelsPerDip)
        {
            MaxTextWidth = width, MaxLineCount = 1, TextAlignment = alignment,
            Trimming = TextTrimming.CharacterEllipsis
        };
        double dx = alignment == TextAlignment.Left ? 0 : alignment == TextAlignment.Right ? width : width / 2;
        dc.DrawText(value, new(point.X - dx, point.Y - value.Height / 2));
    }

    /// <summary>默认属性元数据保证绑定变化后立即重绘。</summary>
    internal static DependencyProperty Option<T, TElement>(string name, T initial) =>
        DependencyProperty.Register(name, typeof(T), typeof(TElement),
            new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>计算时钟方向角度，统一圆弧和触屏旋钮的起点。</summary>
    internal static Point Polar(Point center, double radius, double degrees)
    {
        var angle = degrees * Math.PI / 180;
        return new(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
    }

    /// <summary>分段绘制整圆，避免 360 度弧的起点终点重合。</summary>
    internal static void Arc(this DrawingContext dc, Point center, double radius, double start,
        double sweep, double width, Brush brush)
    {
        if (sweep <= 0) return;
        var line = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (sweep >= 360) { dc.DrawEllipse(null, line, center, radius, radius); return; }
        var arc = new StreamGeometry();
        using (var path = arc.Open())
        {
            path.BeginFigure(Polar(center, radius, start), false, false);
            path.ArcTo(Polar(center, radius, start + sweep), new(radius, radius), 0, sweep > 180,
                SweepDirection.Clockwise, true, false);
        }
        dc.DrawGeometry(null, line, arc);
    }
}
