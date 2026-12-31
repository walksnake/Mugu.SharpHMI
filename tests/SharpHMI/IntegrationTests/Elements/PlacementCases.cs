using System.Windows;
using System.Windows.Controls;
using Mugu.SharpHMI.Wpf;
using static ElementsTests.Program;

namespace ElementsTests;

/// <summary>用 WPF 的实际视觉坐标检测键盘方向、贴边与默认布局。</summary>
internal static class PlacementCases
{
    /// <summary>和双罐示例一样把输入框放在工作区右侧。</summary>
    private static TextBox Show(double x, double y)
    {
        var canvas = Mount(new Canvas());
        var field = new TextBox { Width = 260, Height = 48 };
        Canvas.SetLeft(field, x);
        Canvas.SetTop(field, y);
        canvas.Children.Add(field);
        Flush();
        Check(Keyboard.Show(field));
        Flush();
        return field;
    }

    /// <summary>取变换后的边界，覆盖 Viewbox 的缩放与装饰层偏移。</summary>
    private static Rect Bounds(FrameworkElement control) =>
        control.TransformToVisual(Host).TransformBounds(new Rect(control.RenderSize));

    /// <summary>默认显示数字，右边界内紧随输入框下沿。</summary>
    [Case]
    private static void Show_DefaultBelowNearRightEdge_StaysInside()
    {
        using var scope = new TouchInput().Attach();
        var field = Show(680, 98);
        var view = KeyboardCoordinator.Current!.KeyboardView!;
        var keys = view.Keys.Children.OfType<Panel>().SelectMany(p => p.Children.OfType<Button>())
            .Select(b => b.Content).ToArray();
        Check(keys.Contains("7") && keys.Contains(".") && keys.Contains("ABC") && !keys.Contains("q"));
        var box = Bounds(view);
        Check(Math.Abs(box.Top - Bounds(field).Bottom - 6) <= 1 && box.Right <= Host.ActualWidth + 1);
        Check(box.Left > 520 && box.Height > 300);
        Render(Host, "输入框下方");
    }

    /// <summary>宁可翻转到上面，也不把足够大的上方空间留空。</summary>
    [Case]
    private static void Show_BottomField_FlipsAboveWithoutScrolling()
    {
        using var scope = new TouchInput().Attach();
        var field = Show(300, 525);
        var box = Bounds(KeyboardCoordinator.Current!.KeyboardView!);
        var editor = Bounds(field);
        Check(Math.Abs(editor.Top - box.Bottom - 6) <= 1 && box.Top >= 0);
        Check(Math.Abs(box.Left + box.Width / 2 - (editor.Left + editor.Width / 2)) <= 1);
        Check(Canvas.GetTop(field) == 525 && box.Height > 300);
        Render(Host, "输入框上方");
    }

    /// <summary>上下均不足时键盘仍然完整，输入目标移动后重新选择方向。</summary>
    [Case]
    private static void Arrange_SmallGapAndMovedField_TracksEditor()
    {
        using var scope = new TouchInput().Attach();
        var field = Show(5, 315);
        var view = KeyboardCoordinator.Current!.KeyboardView!;
        var box = Bounds(view);
        Check(box.Top >= -1 && box.Bottom < Bounds(field).Top && box.Left >= -1);
        Canvas.SetTop(field, 12);
        Flush();
        Check(Math.Abs(Bounds(view).Top - Bounds(field).Bottom - 6) <= 1);
    }
}
