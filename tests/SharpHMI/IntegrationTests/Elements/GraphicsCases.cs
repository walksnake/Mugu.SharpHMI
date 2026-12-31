using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Mugu.SharpHMI.Wpf;
using static ElementsTests.Program;

namespace ElementsTests;

/// <summary>图形用例使用独立点表和真实 WPF 元素。</summary>
internal static class GraphicsCases
{
    /// <summary>每个像素桶都应保留峰谷，坏质量数据不能被折线跳过。</summary>
    [Case]
    private static void Reduce_PeakAndGap_PreservesBothEnds()
    {
        ChartSample[] samples = [new(0, 2), new(1, 1), new(2, 100), new(3, -10), new(4, 0),
            new(5, 10, false), new(6, 2), new(7, 1)];
        var reduced = SampleReduction.Reduce(samples, 20).ToArray();
        Check(reduced.SequenceEqual(new[] { samples[0], samples[2], samples[3], samples[4], samples[5], samples[6], samples[7] }));
    }

    /// <summary>点数过多时无图表订阅也不改变源集合。</summary>
    [Case]
    private static void Render_TimeMode_KeepsSourceAndGaps()
    {
        var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var data = Enumerable.Range(0, 8192).Select(n =>
            new ChartSample(start + n * 1000, 60 + 28 * Math.Sin(n / 200.0), n < 3600 || n > 4200)).ToArray();
        var chart = Mount(new Chart { ItemsSource = data, Minimum = 0, Maximum = 100, Unit = "%" });
        Render(chart, "时间趋势");
        chart.Zoom(3);
        Render(chart);
        chart.Pick(new(480, 316));
        Check(chart.SelectedSample?.X > data[5000].X);
        chart.Reset();
        Check(chart.SelectedSample == null && data.Count(s => !s.IsGood) == 601);
    }

    /// <summary>相同的 X 仍能选择不同的测量值。</summary>
    [Case]
    private static void Pick_SameXInXy_PreservesPairOrder()
    {
        ObservableCollection<ChartSample> data = [new(0, 0), new(1, 1), new(1, 0), new(0, 1)];
        var chart = Mount(new Chart { ItemsSource = data, Mode = ChartMode.XY });
        Render(chart);
        chart.Pick(new(923, 58));
        Check(chart.SelectedSample == data[1]);
        chart.Pick(new(924, 610));
        Check(chart.SelectedSample == data[2]);
        data.Add(new(0, 0));
        Render(chart);
        Check(data[3].X == 0 && data[2].X == 1);
    }

    /// <summary>视觉指针可以限幅，模型仍应保留实际越界值。</summary>
    [Case]
    private static void Render_ModesAndBadQuality_RetainsActualValue()
    {
        var grid = Mount(new UniformGrid { Columns = 3, Rows = 2 });
        foreach (var mode in Enum.GetValues<GaugeMode>())
            grid.Children.Add(new DialGauge { Mode = mode, Value = 72.5, Unit = "%", Warning = 85 });
        var error = new DialGauge { Value = 123.4, Unit = "%" };
        var invalid = new DialGauge { Value = 45, IsGood = false, Mode = GaugeMode.Arc };
        grid.Children.Add(error);
        grid.Children.Add(invalid);
        grid.Children.Add(new Knob { Value = 72.5, Unit = "%", Step = .5 });
        Render(grid, "仪表");
        Check(error.Value == 123.4 && invalid.Value == 45 && !invalid.IsGood);
    }

    /// <summary>跨越正负 180 度时只移动最小角度。</summary>
    [Case]
    private static void Delta_CrossingSeam_ReturnsShortestArc()
    {
        Check(Knob.Delta(179, -179) == 2);
        Check(Knob.Delta(-179, 179) == -2);
        var metadata = (FrameworkPropertyMetadata)ScaleElement.ValueProperty.GetMetadata(typeof(Knob));
        Check(metadata.BindsTwoWayByDefault);
    }

    /// <summary>以示例仪表的实际高度留存标注位置供目视复核。</summary>
    [Case]
    private static void Render_SmallDial_SeparatesScaleAndReading()
    {
        var grid = Mount(new UniformGrid { Columns = 3, Rows = 1, Height = 155 });
        foreach (var value in new[] { 0d, 48.5, 123.4 })
            grid.Children.Add(new DialGauge { Mode = GaugeMode.Pointer, Value = value, Unit = "%" });
        Render(grid, "小尺寸指针表");
        Check(grid.Children.OfType<DialGauge>().All(d => d.ActualHeight == 155));
    }

    /// <summary>壳体、边面和顶面都是有效的三角形。</summary>
    [Case]
    private static void Build_SingleSlice_GeneratesSolidMesh()
    {
        var slice = PieMesh.Build(0, 0, Math.Tau, true);
        var mesh = (MeshGeometry3D)slice.Geometry;
        Check(mesh.Positions.Count > 100 && mesh.Positions.Count % 3 == 0);
        Check(mesh.Positions.Min(p => p.Y) == 0 && mesh.Positions.Max(p => p.Y) > 0);
    }

    /// <summary>零份额不生成三维扇区，图例仍可选择零值项。</summary>
    [Case]
    private static void Render_ZeroAndManySlices_UsesOriginalIndex()
    {
        ObservableCollection<PieSlice> items = [new("缺料", 0)];
        var pie = Mount(new PieChart3D { ItemsSource = items });
        Render(pie);
        var root = (Grid)VisualTreeHelper.GetChild(pie, 0);
        var viewport = (Viewport3D)root.Children[0];
        var scene = (Model3DGroup)((ModelVisual3D)viewport.Children[0]).Content;
        Check(scene.Children.OfType<GeometryModel3D>().Count() == 0);
        items.Add(new("运行", 73));
        items.Add(new("待机", 12));
        items.Add(new("维护中的设备，图例应保留全部文字并在小屏上允许换行", 15));
        var legend = (StackPanel)((ScrollViewer)root.Children[1]).Content;
        ((Button)legend.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(pie.SelectedIndex == 2);
        Render(pie, "立体饼图");
        scene = (Model3DGroup)((ModelVisual3D)viewport.Children[0]).Content;
        Check(scene.Children.OfType<GeometryModel3D>().Count() == 3);
    }
}
