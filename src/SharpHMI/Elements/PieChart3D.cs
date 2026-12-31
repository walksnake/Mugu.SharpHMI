using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Mugu.SharpHMI.Wpf;

/// <summary>支持扇区命中和图例选取的独立三维图表。</summary>
public sealed class PieChart3D : SampleElement<PieSlice>
{
    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
        nameof(SelectedIndex), typeof(int), typeof(PieChart3D), new FrameworkPropertyMetadata(-1,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (owner, _) => ((PieChart3D)owner).Refresh()));

    public int SelectedIndex { get => (int)GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }

    private readonly Dictionary<Model3D, int> sectors = [];
    private readonly Grid root = new();
    private readonly StackPanel legend = new();
    private readonly Viewport3D viewport = new() { ClipToBounds = true };
    private readonly OrthographicCamera camera = new(new(0, 4, 4), new(0, -4, -4), new(0, 1, 0), 2.5);
    private readonly TextBlock empty = new()
    {
        Foreground = Drawing.Hint, FontSize = 15,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>图例滚动与三维视口隔开，狭长标签不挤占饼图。</summary>
    public PieChart3D()
    {
        AddVisualChild(root);
        AddLogicalChild(root);
        root.ColumnDefinitions.Add(new() { Width = new(1.3, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        viewport.Camera = camera;
        viewport.MouseLeftButtonDown += SelectSector;
        viewport.SizeChanged += (_, _) => camera.Width = Math.Max(2.5, 2 * viewport.ActualWidth /
            Math.Max(1, viewport.ActualHeight));
        var scroll = new ScrollViewer
        {
            Content = legend, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            PanningMode = PanningMode.VerticalOnly, VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(scroll, 1);
        root.Children.Add(viewport);
        root.Children.Add(scroll);
        root.Children.Add(empty);
        Refresh();
    }

    protected override int VisualChildrenCount => 1;

    /// <summary>把布局委托给带滚动条的网格。</summary>
    protected override Visual GetVisualChild(int index) =>
        index == 0 ? root : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>在 StackPanel 中保留有限高度，避免长列表撑开整个页面。</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        var size = new Size(Math.Min(480, availableSize.Width), Math.Min(230, availableSize.Height));
        root.Measure(new(double.IsFinite(availableSize.Width) ? availableSize.Width : size.Width,
            double.IsFinite(availableSize.Height) ? availableSize.Height : size.Height));
        return size;
    }

    /// <summary>保持三维视口和图例共用相同高度。</summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        root.Arrange(new Rect(finalSize));
        return finalSize;
    }

    /// <summary>用 WPF 的三维拾取结果选择原始数据项。</summary>
    private void SelectSector(object sender, MouseButtonEventArgs e)
    {
        var hit = VisualTreeHelper.HitTest(viewport, e.GetPosition(viewport));
        if (hit is RayMeshGeometry3DHitTestResult result && sectors.TryGetValue(result.ModelHit, out var index))
            SetCurrentValue(SelectedIndexProperty, index);
        e.Handled = true;
    }

    /// <summary>零和数据给出独立提示，负值或非数拒绝生成误导图形。</summary>
    protected override void Refresh()
    {
        var slices = Items.ToArray();
        var total = slices.Sum(s => s.Value);
        var valid = slices.All(s => s.Value >= 0) && double.IsFinite(total);
        var offset = VisualTreeHelper.GetParent(legend) == null ? null : FindScroll();
        var scroll = offset?.VerticalOffset ?? 0;
        sectors.Clear();
        legend.Children.Clear();
        viewport.Children.Clear();
        empty.Visibility = valid && total > 0 ? Visibility.Collapsed : Visibility.Visible;
        empty.Text = valid ? Drawing.Local("合计为零", "No values") : Drawing.Local("数据无效", "Invalid data");
        if (!valid) return;
        var scene = new Model3DGroup();
        scene.Children.Add(new AmbientLight(Color.FromRgb(122, 122, 122)));
        scene.Children.Add(new DirectionalLight(Colors.White, new Vector3D(.3, -1, .15)));
        double start = -Math.PI / 2;
        for (int index = 0; index < slices.Length; index++)
            start += AddSlice(scene, slices[index], total, index, start);
        viewport.Children.Add(new ModelVisual3D { Content = scene });
        offset?.ScrollToVerticalOffset(scroll);
    }

    /// <summary>切换选区时保留图例滚动位置。</summary>
    private ScrollViewer? FindScroll() => root.Children.OfType<ScrollViewer>().FirstOrDefault();

    /// <summary>图例与三维网格共享相同份额，零值保留图例。</summary>
    private double AddSlice(Model3DGroup scene, PieSlice slice, double total, int index, double start)
    {
        var fraction = total > 0 ? slice.Value / total : 0;
        var sweep = fraction * Math.Tau;
        legend.Children.Add(LegendButton(slice, index, fraction));
        if (sweep > 0)
        {
            var model = PieMesh.Build(index, start, sweep, SelectedIndex == index);
            sectors.Add(model, index);
            scene.Children.Add(model);
        }
        return sweep;
    }

    /// <summary>长名称自动换行，数值始终位于独立行供直接触摸。</summary>
    private Button LegendButton(PieSlice slice, int index, double fraction)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = slice.Label, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Drawing.Ink
        });
        content.Children.Add(new TextBlock
        {
            Text = $"{slice.Value:0.##}   ·   {fraction:P1}", FontSize = 12, Foreground = Drawing.Hint
        });
        var button = new Button
        {
            Content = content, BorderThickness = new(5, 0, 0, 0), BorderBrush = PieMesh.ColorFor(index),
            Background = SelectedIndex == index ? Drawing.Faint : Brushes.Transparent, MinHeight = 48,
            Margin = new(4), Padding = new(8, 3, 4, 3), HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        button.Click += (_, _) => SetCurrentValue(SelectedIndexProperty, index);
        return button;
    }
}
