using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>按压只发出请求，选中态由路由或设备反馈决定。</summary>
public class SelectableButton : Button
{
    /// <summary>单色矢量图可跟随选中前景，彩色位图默认保持原色。</summary>
    public static readonly DependencyProperty TintIconProperty = DependencyProperty.Register(
        nameof(TintIcon), typeof(bool), typeof(SelectableButton), new PropertyMetadata(false));
    public bool TintIcon { get => (bool)GetValue(TintIconProperty); set => SetValue(TintIconProperty, value); }

    /// <summary>保留普通按钮命令和无障碍行为，仅覆盖默认模板。</summary>
    static SelectableButton() => DefaultStyleKeyProperty.OverrideMetadata(typeof(SelectableButton),
        new FrameworkPropertyMetadata(typeof(SelectableButton)));

    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(
        nameof(Selected), typeof(bool), typeof(SelectableButton), new PropertyMetadata(false));
    public bool Selected { get => (bool)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(SelectableButton), new PropertyMetadata(""));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(ImageSource), typeof(SelectableButton), new PropertyMetadata(null));
    public ImageSource? Icon { get => (ImageSource?)GetValue(IconProperty); set => SetValue(IconProperty, value); }

    public static readonly DependencyProperty IconWidthProperty = DependencyProperty.Register(
        nameof(IconWidth), typeof(double), typeof(SelectableButton), new PropertyMetadata(24d));
    public double IconWidth { get => (double)GetValue(IconWidthProperty); set => SetValue(IconWidthProperty, value); }

    public static readonly DependencyProperty IconHeightProperty = DependencyProperty.Register(
        nameof(IconHeight), typeof(double), typeof(SelectableButton), new PropertyMetadata(24d));
    public double IconHeight { get => (double)GetValue(IconHeightProperty); set => SetValue(IconHeightProperty, value); }

    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(Orientation), typeof(SelectableButton), new PropertyMetadata(Orientation.Horizontal));
    public Orientation Orientation { get => (Orientation)GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(SelectableButton), new PropertyMetadata(new CornerRadius(8)));
    public CornerRadius CornerRadius { get => (CornerRadius)GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }

    public static readonly DependencyProperty SelectedBackgroundProperty = DependencyProperty.Register(
        nameof(SelectedBackground), typeof(Brush), typeof(SelectableButton), new PropertyMetadata(Brushes.RoyalBlue));
    public Brush SelectedBackground { get => (Brush)GetValue(SelectedBackgroundProperty); set => SetValue(SelectedBackgroundProperty, value); }

    public static readonly DependencyProperty SelectedForegroundProperty = DependencyProperty.Register(
        nameof(SelectedForeground), typeof(Brush), typeof(SelectableButton), new PropertyMetadata(Brushes.White));
    public Brush SelectedForeground { get => (Brush)GetValue(SelectedForegroundProperty); set => SetValue(SelectedForegroundProperty, value); }
}
