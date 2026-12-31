using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>可触摸的趋势和 XY 视图。消费已关联的快照，不拥有采集任务。</summary>
public sealed class Chart : SampleElement<ChartSample>
{
    public static readonly DependencyProperty ModeProperty = Drawing.Option<ChartMode, Chart>(nameof(Mode), ChartMode.Time);
    public static readonly DependencyProperty UnitProperty = Drawing.Option<string, Chart>(nameof(Unit), "");
    public static readonly DependencyProperty MinimumProperty = Drawing.Option<double, Chart>(nameof(Minimum), double.NaN);
    public static readonly DependencyProperty MaximumProperty = Drawing.Option<double, Chart>(nameof(Maximum), double.NaN);
    private static readonly DependencyPropertyKey CursorKey = DependencyProperty.RegisterReadOnly(
        nameof(SelectedSample), typeof(ChartSample?), typeof(Chart), new PropertyMetadata(null));
    public static readonly DependencyProperty SelectedSampleProperty = CursorKey.DependencyProperty;
    public ChartSample? SelectedSample => (ChartSample?)GetValue(SelectedSampleProperty);
    public ChartMode Mode { get => (ChartMode)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    private double zoom = 1;
    private double x0, x1, y0, y1;
    private ChartSample[] source = [];
    private Rect Plot => new(54, 56, Math.Max(1, ActualWidth - 90), Math.Max(1, ActualHeight - 84));

    /// <summary>上下限可由宿主指定，否则按可用样本自动调整。</summary>
    private bool SetBounds()
    {
        source = Items.ToArray();
        if (SelectedSample is { } selected && !source.Contains(selected)) SetValue(CursorKey, null);
        var valid = source.Where(p => p.Usable).ToArray();
        if (valid.Length == 0) return false;
        var xs = source.Where(p => double.IsFinite(p.X)).Select(p => p.X).ToArray();
        var min = xs.Min();
        var max = xs.Max();
        if (max == min) { min -= 1; max += 1; }
        var width = (max - min) / zoom;
        var center = SelectedSample?.X ?? (Mode == ChartMode.Time ? max : (max + min) / 2);
        x0 = Math.Clamp(center - width / 2, min, Math.Max(min, max - width));
        x1 = x0 + width;
        y0 = double.IsFinite(Minimum) ? Minimum : valid.Min(p => p.Y);
        y1 = double.IsFinite(Maximum) ? Maximum : valid.Max(p => p.Y);
        if (y1 == y0) { y1 += 1; y0 -= 1; }
        return x1 > x0 && y1 > y0 && double.IsFinite(x1 - x0) && double.IsFinite(y1 - y0);
    }

    /// <summary>避免组装时无默认高度造成图表不可见。</summary>
    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(360, availableSize.Width), Math.Min(216, availableSize.Height));

    /// <summary>背景也接受点按，触摸游标可选中稀疏数据。</summary>
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (ActualWidth < 182 || ActualHeight < 110) return;
        if (!SetBounds())
        {
            dc.Label(this, new(ActualWidth / 2, ActualHeight / 2), Drawing.Local("暂无有效样本", "No valid samples"),
                15, Drawing.Hint);
            return;
        }
        DrawGrid(dc);
        dc.PushClip(new RectangleGeometry(Plot));
        DrawSeries(dc);
        dc.Pop();
        DrawCursor(dc);
        DisplayTools(dc);
    }

    /// <summary>工程值映射为图表像素，保留越过视窗边界的连续线段。</summary>
    private Point Map(ChartSample sample) => new(Plot.Left + (sample.X - x0) / (x1 - x0) * Plot.Width,
        Plot.Bottom - (sample.Y - y0) / (y1 - y0) * Plot.Height);

    /// <summary>短周期显示毫秒，跨天历史显示日期。</summary>
    private string Axis(double x)
    {
        if (Mode == ChartMode.XY || x is < -62135596800000 or > 253402300799999) return x.ToString("0.##");
        var format = (x1 - x0) switch { < 5000 => "ss.fff", > 86400000 => "MM-dd HH:mm", _ => "HH:mm:ss" };
        return DateTimeOffset.FromUnixTimeMilliseconds((long)x).ToLocalTime().ToString(format);
    }

    /// <summary>按视口宽度限制标签数量。</summary>
    private void DrawGrid(DrawingContext dc)
    {
        var pen = new Pen(Drawing.Faint, 1);
        int rows = Math.Clamp((int)(Plot.Height / 34), 1, 5);
        int columns = Math.Clamp((int)(Plot.Width / 96), 1, 8);
        for (int i = 0; i <= rows; i++)
        {
            var y = Plot.Bottom - Plot.Height * i / rows;
            dc.DrawLine(pen, new(Plot.Left, y), new(Plot.Right, y));
            dc.Label(this, new(45, y), (y0 + (y1 - y0) * i / rows).ToString("0.##"),
                12, Drawing.Hint, 44, TextAlignment.Right);
        }
        for (int i = 0; i <= columns; i++)
        {
            var x = Plot.Left + Plot.Width * i / columns;
            dc.DrawLine(pen, new(x, Plot.Bottom), new(x, Plot.Top));
            dc.Label(this, new(x, Plot.Bottom + 16), Axis(x0 + (x1 - x0) * i / columns), 11, Drawing.Hint, 72);
        }
    }

    /// <summary>收到无效点后重新开始路径，不跨质量缺口补线。</summary>
    private void DrawSeries(DrawingContext dc)
    {
        var samples = Mode == ChartMode.XY ? source : SampleReduction.Reduce(source, (x1 - x0) / Plot.Width);
        var geometry = new StreamGeometry();
        bool start = true;
        using (var path = geometry.Open())
        {
            foreach (var sample in samples)
            {
                if (!sample.Usable) { start = true; continue; }
                var point = Map(sample);
                if (start) path.BeginFigure(point, false, false);
                else path.LineTo(point, true, false);
                if (start || source.Length < 25) dc.DrawEllipse(Drawing.Teal, null, point, 2.5, 2.5);
                start = false;
            }
        }
        dc.DrawGeometry(null, new Pen(Drawing.Teal, 2.25), geometry);
    }

    /// <summary>无游标时显示最近值，缺口期间明确提示缺失。</summary>
    private void DrawCursor(DrawingContext dc)
    {
        var sample = SelectedSample ?? source[^1];
        var label = sample.Usable ? $"{Axis(sample.X)}   ·   {sample.Y:0.##}{Unit}" : Drawing.Local("采样中断", "Gap");
        dc.Label(this, new(Plot.Left, 23), label, 14, Drawing.Ink, Math.Max(1, ActualWidth - 208), TextAlignment.Left);
        if (!SelectedSample.HasValue || !sample.Usable) return;
        var point = Map(sample);
        if (!Plot.Contains(point)) return;
        var pen = new Pen(Drawing.Blue, 1) { DashStyle = DashStyles.Dash };
        dc.DrawLine(pen, new(point.X, Plot.Top), new(point.X, Plot.Bottom));
        dc.DrawEllipse(Drawing.Blue, new Pen(Brushes.White, 2), point, 6, 6);
    }

    /// <summary>显式放大、缩小和重置，任何操作均无需鼠标滚轮。</summary>
    private void DisplayTools(DrawingContext dc)
    {
        var labels = new[] { "−", "+", "1×" };
        for (int i = 0; i < labels.Length; i++)
        {
            double x = ActualWidth - (3 - i) * 50;
            dc.DrawRoundedRectangle(Drawing.Faint, null, new Rect(x, 0, 46, 44), 6, 6);
            dc.Label(this, new(x + 23, 22), labels[i], 17, Drawing.Ink);
        }
    }

    /// <summary>缩放以当前游标为中心，无游标时跟踪最新的时间端。</summary>
    public void Zoom(double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0) throw new ArgumentOutOfRangeException(nameof(factor));
        zoom = Math.Clamp(zoom * factor, 1, 128);
        InvalidateVisual();
    }

    /// <summary>清除游标并恢复完整视野。</summary>
    public void Reset()
    {
        SetValue(CursorKey, null);
        zoom = 1;
        InvalidateVisual();
    }

    /// <summary>可触区域内按实测距离选点，XY 相同 X 的不同 Y 仍可分别选中。</summary>
    internal void Pick(Point point)
    {
        if (point.X >= ActualWidth - 150 && point.Y <= 44)
        {
            if (point.X >= ActualWidth - 50) Reset();
            else Zoom(point.X < ActualWidth - 100 ? .5 : 2);
            return;
        }
        var valid = source.Where(p => p.Usable && Plot.Contains(Map(p)));
        var sample = valid.OrderBy(p => (Map(p) - point).LengthSquared).Cast<ChartSample?>().FirstOrDefault();
        SetValue(CursorKey, sample);
        InvalidateVisual();
    }

    /// <summary>触摸由 WPF 提升为统一的鼠标点击。</summary>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Pick(e.GetPosition(this));
        e.Handled = true;
    }

    /// <summary>桌面宿主也可快速缩放。</summary>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(e.Delta > 0 ? 2 : .5);
        e.Handled = true;
    }
}
