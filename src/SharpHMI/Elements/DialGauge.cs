using System.Windows;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>弧形、整圆和指针复用相同工程单位及量程。</summary>
public enum GaugeMode { Ring, Arc, Pointer }

/// <summary>只读仪表。失效时隐藏指针以免误导。</summary>
public sealed class DialGauge : ScaleElement
{
    public static readonly DependencyProperty ModeProperty = Drawing.Option<GaugeMode, DialGauge>(nameof(Mode), GaugeMode.Pointer);
    public GaugeMode Mode { get => (GaugeMode)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }

    /// <summary>量程区间与实际值用独立圆弧呈现。</summary>
    protected override void OnRender(DrawingContext dc)
    {
        if (Radius < 15) return;
        var ring = Mode == GaugeMode.Ring;
        var start = ring ? -90 : 135;
        var sweep = ring ? 360 : 270;
        var width = Radius * (Mode == GaugeMode.Pointer ? .075 : .13);
        dc.Arc(Center, Radius, start, sweep, width, Drawing.Faint);
        if (Valid && Warning >= Minimum && Warning < Maximum)
        {
            double warning = (Warning - Minimum) / (Maximum - Minimum);
            dc.Arc(Center, Radius, start + sweep * warning, sweep * (1 - warning), width, Drawing.Orange);
        }
        dc.Arc(Center, Radius, start, sweep * Fraction, width, Signal);
        if (!ring) DrawTicks(dc);
        if (Mode == GaugeMode.Pointer && Valid) DrawPointer(dc, start + sweep * Fraction);
        Reading(dc, Mode == GaugeMode.Pointer ? .74 : 0, Radius * 1.45);
    }

    /// <summary>小尺寸时精简刻度，避免数字彼此重叠。</summary>
    private void DrawTicks(DrawingContext dc)
    {
        var ink = new Pen(Drawing.Hint, 1.2);
        for (int index = 0; index <= 20; index++)
        {
            double angle = 135 + 13.5 * index;
            var major = index % 5 == 0;
            dc.DrawLine(ink, Drawing.Polar(Center, Radius * .87, angle),
                Drawing.Polar(Center, Radius * (major ? .76 : .81), angle));
            if (!major || Radius < 46 || (Radius < 84 && index % 10 != 0)) continue;
            if (Mode == GaugeMode.Pointer && Valid && Math.Abs(index / 20.0 - Fraction) < .045) continue;
            double label = Minimum + index * (Maximum - Minimum) / 20;
            dc.Label(this, Drawing.Polar(Center, Radius * .61, angle), label.ToString("0.#"),
                Math.Clamp(Radius * .14, 10, 17), Drawing.Hint, Radius * .47);
        }
    }

    /// <summary>表针使用归一化角度，越界仍保留实际数值。</summary>
    private void DrawPointer(DrawingContext dc, double angle)
    {
        var pen = new Pen(Signal, Radius * .048) { EndLineCap = PenLineCap.Round };
        dc.DrawLine(pen, Center, Drawing.Polar(Center, Radius * .79, angle));
        dc.DrawEllipse(Signal, new Pen(Brushes.White, 2), Center, Radius * .105, Radius * .105);
    }
}
