using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>触控旋钮只更新草稿绑定，不调用动作或触发设备写入。</summary>
public sealed class Knob : ScaleElement
{
    public static readonly DependencyProperty StepProperty = Drawing.Option<double, Knob>(nameof(Step), 1);
    public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }
    private double previous;
    private double position;

    /// <summary>双向默认值仅适用于本地草稿。</summary>
    static Knob() => ValueProperty.OverrideMetadata(typeof(Knob), new FrameworkPropertyMetadata(0d,
        FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>全圆透明底保证指针和空白区域都可触摸。</summary>
    protected override void OnRender(DrawingContext dc)
    {
        if (Radius < 15) return;
        dc.DrawEllipse(Brushes.Transparent, null, Center, Radius + 10, Radius + 10);
        dc.Arc(Center, Radius, 135, 270, Radius * .09, Drawing.Faint);
        dc.Arc(Center, Radius, 135, 270 * Fraction, Radius * .09, Signal);
        dc.DrawEllipse(Brushes.White, new Pen(Drawing.Faint, 2), Center, Radius * .82, Radius * .82);
        var indicator = Drawing.Polar(Center, Radius * .68, 135 + 270 * Fraction);
        if (Valid) dc.DrawEllipse(Signal, null, indicator, Radius * .078, Radius * .078);
        Reading(dc, 0, Radius * 1.2);
    }

    /// <summary>从按下位置起算增量，抓取时不跳到绝对角度。</summary>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!Valid || !double.IsFinite(Step) || Step <= 0 || !CaptureMouse()) return;
        previous = Angle(e.GetPosition(this));
        position = Fraction * 270;
        e.Handled = true;
    }

    /// <summary>在负 180 度到正 180 度的接缝处选择最短路径。</summary>
    internal static double Delta(double start, double end) => (end - start + 540) % 360 - 180;

    /// <summary>只有受控手势能更改草稿，中心附近忽略不稳定角度。</summary>
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured || !Valid || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(this);
        if ((point - Center).Length < Radius * .18) return;
        var angle = Angle(point);
        position = Math.Clamp(position + Delta(previous, angle), 0, 270);
        previous = angle;
        var raw = position * (Maximum - Minimum) / 270;
        var snapped = Minimum + Math.Round(raw / Step, MidpointRounding.AwayFromZero) * Step;
        if (double.IsFinite(snapped))
            SetCurrentValue(ValueProperty, position == 270 ? Maximum : Math.Clamp(snapped, Minimum, Maximum));
        e.Handled = true;
    }

    /// <summary>按屏幕角度采样，使用 WPF 对触摸提升后的统一鼠标流。</summary>
    private double Angle(Point point) => Math.Atan2(point.Y - Center.Y, point.X - Center.X) * 180 / Math.PI;

    /// <summary>释放手势，保留本地草稿供宿主确认或放弃。</summary>
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        e.Handled = true;
    }
}
