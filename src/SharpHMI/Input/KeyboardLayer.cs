using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>先贴在输入框下沿，放不下时贴上沿，横向对齐中心并限制到工作区。</summary>
internal sealed class KeyboardLayer : Adorner
{
    private const double Gap = 6;
    private readonly Grid root;
    private readonly FrameworkElement field;
    private readonly Viewbox box;
    private readonly VisualCollection visuals;
    private Rect anchor;
    internal SoftKeyboard View { get; }

    /// <summary>外部点击只撤销编辑，不能穿透到背后的命令按钮。</summary>
    internal KeyboardLayer(UIElement target, FrameworkElement editor, SoftKeyboard view, Action cancel) : base(target)
    {
        View = view;
        field = editor;
        root = new Grid { Background = new SolidColorBrush(Color.FromArgb(68, 7, 25, 40)) };
        box = new Viewbox { Child = view, StretchDirection = StretchDirection.DownOnly };
        root.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource != root) return;
            e.Handled = true;
            cancel();
        };
        visuals = new(this) { root, box };
        field.LayoutUpdated += Follow;
    }

    /// <summary>移除与原页面的关联，允许虚拟化回收。</summary>
    internal void Detach() => field.LayoutUpdated -= Follow;

    /// <summary>跟踪重新排版或缩放后的实际位置，绝不主动滚动原字段。</summary>
    private void Follow(object? sender, EventArgs e)
    {
        if (field.IsVisible && AdornedElement.IsAncestorOf(field) && Bounds() != anchor)
            InvalidateMeasure();
    }

    /// <summary>坐标全部以当前内容根的 DIP 计，不混用屏幕像素。</summary>
    private Rect Bounds() => field.TransformToVisual(AdornedElement).TransformBounds(new Rect(field.RenderSize));

    /// <summary>独立弹窗由 WPF 在所在显示器上按相同优先级选择位置。</summary>
    internal static CustomPopupPlacement[] PopupPositions(Size keyboard, Size target, Point offset)
    {
        var x = (target.Width - keyboard.Width) / 2;
        return [new(new(x, target.Height + Gap), PopupPrimaryAxis.Horizontal),
                new(new(x, -keyboard.Height - Gap), PopupPrimaryAxis.Horizontal)];
    }

    protected override int VisualChildrenCount => visuals.Count;
    /// <summary>让 WPF 执行命中测试和跨 DPI 重绘。</summary>
    protected override Visual GetVisualChild(int index) => visuals[index];

    /// <summary>装饰层始终覆盖当前内容区域，脱离滚动容器。</summary>
    protected override Size MeasureOverride(Size constraint)
    {
        var size = AdornedElement.RenderSize;
        root.Measure(size);
        if (AdornedElement == field || AdornedElement.IsAncestorOf(field)) anchor = Bounds();
        View.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        box.Measure(Placement(anchor, size, View.DesiredSize).Size);
        return size;
    }

    /// <summary>仅在上下均放不下时等比缩小。占满整个窗口的编辑器保留独立草稿区。</summary>
    internal static Rect Placement(Rect field, Size area, Size keyboard)
    {
        var above = Math.Max(0, field.Top - Gap);
        var below = Math.Max(0, area.Height - field.Bottom - Gap);
        var scale = Math.Min(1, area.Width / Math.Max(1, keyboard.Width));
        var down = below >= keyboard.Height * scale || below >= above;
        var room = down ? below : above;
        if (room < 1) room = area.Height;
        scale = Math.Min(scale, room / Math.Max(1, keyboard.Height));
        var width = keyboard.Width * scale;
        var height = keyboard.Height * scale;
        var x = Math.Clamp(field.Left + (field.Width - width) / 2, 0, Math.Max(0, area.Width - width));
        var y = down ? field.Bottom + Gap : field.Top - Gap - height;
        return new Rect(x, Math.Clamp(y, 0, Math.Max(0, area.Height - height)), width, height);
    }

    /// <summary>布局更新时重新定位，预览变高也能改到上方。</summary>
    protected override Size ArrangeOverride(Size size)
    {
        root.Arrange(new Rect(size));
        if (AdornedElement == field || AdornedElement.IsAncestorOf(field)) anchor = Bounds();
        box.Arrange(Placement(anchor, size, View.DesiredSize));
        return size;
    }
}
