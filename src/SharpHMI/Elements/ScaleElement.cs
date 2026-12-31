using System.Windows;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>仪表量程只用于显示映射，越界不会截断原始读数。</summary>
public abstract class ScaleElement : FrameworkElement
{
    public static readonly DependencyProperty MinimumProperty = Drawing.Option<double, ScaleElement>(nameof(Minimum), 0);
    public static readonly DependencyProperty MaximumProperty = Drawing.Option<double, ScaleElement>(nameof(Maximum), 100);
    public static readonly DependencyProperty UnitProperty = Drawing.Option<string, ScaleElement>(nameof(Unit), "");
    public static readonly DependencyProperty ValueProperty = Drawing.Option<double, ScaleElement>(nameof(Value), 0);
    public static readonly DependencyProperty IsGoodProperty = Drawing.Option<bool, ScaleElement>(nameof(IsGood), true);
    public static readonly DependencyProperty WarningProperty = Drawing.Option<double, ScaleElement>(nameof(Warning), double.NaN);

    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public bool IsGood { get => (bool)GetValue(IsGoodProperty); set => SetValue(IsGoodProperty, value); }
    public double Warning { get => (double)GetValue(WarningProperty); set => SetValue(WarningProperty, value); }

    protected Point Center => new(ActualWidth / 2, ActualHeight / 2);
    protected double Radius => Math.Max(0, Math.Min(Center.X, Center.Y) - 12);
    protected bool Valid => IsGood && double.IsFinite(Value) && double.IsFinite(Maximum - Minimum) && Maximum > Minimum;
    protected double Fraction => Valid ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1) : 0;
    private bool Outside => Value > Maximum || Value < Minimum;
    protected Brush Signal => !Valid ? Drawing.Hint : Outside ? Drawing.Red : Value >= Warning ? Drawing.Orange : Drawing.Teal;

    /// <summary>默认圆形尺寸，父容器可自由伸缩。</summary>
    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(172, availableSize.Width), Math.Min(172, availableSize.Height));

    /// <summary>无效和越界均显示文字提示，不能仅靠颜色区分。</summary>
    protected void Reading(DrawingContext dc, double y, double width)
    {
        var value = Valid ? string.Concat(Value.ToString("0.##"), Unit) : "—";
        var caption = !Valid ? Drawing.Local("无效", "Invalid") : Outside ? Drawing.Local("越界", "Range") : "";
        var point = new Point(Center.X, Center.Y + y * Radius);
        dc.Label(this, point, value, Math.Clamp(Radius * .27, 11, 30), Signal, width);
        if (caption.Length > 0)
            dc.Label(this, new(Center.X, point.Y + Radius * .25), caption, Math.Clamp(Radius * .16, 10, 18),
                Signal, width);
    }
}
