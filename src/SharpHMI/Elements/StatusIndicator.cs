using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>可空状态以问号区分无效采样和已确认的关闭。</summary>
public class StatusIndicator : Control
{
    /// <summary>保留可覆盖的主题资源。</summary>
    static StatusIndicator() => DefaultStyleKeyProperty.OverrideMetadata(typeof(StatusIndicator),
        new FrameworkPropertyMetadata(typeof(StatusIndicator)));

    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(bool?), typeof(StatusIndicator), new PropertyMetadata(null));
    public bool? State { get => (bool?)GetValue(StateProperty); set => SetValue(StateProperty, value); }

    public static readonly DependencyProperty OnColorProperty = DependencyProperty.Register(
        nameof(OnColor), typeof(Brush), typeof(StatusIndicator), new PropertyMetadata(Brushes.LimeGreen));
    public Brush OnColor { get => (Brush)GetValue(OnColorProperty); set => SetValue(OnColorProperty, value); }

    public static readonly DependencyProperty OffColorProperty = DependencyProperty.Register(
        nameof(OffColor), typeof(Brush), typeof(StatusIndicator), new PropertyMetadata(Brushes.SlateGray));
    public Brush OffColor { get => (Brush)GetValue(OffColorProperty); set => SetValue(OffColorProperty, value); }

    public static readonly DependencyProperty UnknownColorProperty = DependencyProperty.Register(
        nameof(UnknownColor), typeof(Brush), typeof(StatusIndicator), new PropertyMetadata(Brushes.DarkOrange));
    public Brush UnknownColor { get => (Brush)GetValue(UnknownColorProperty); set => SetValue(UnknownColorProperty, value); }

    public static readonly DependencyProperty StatusTextProperty = DependencyProperty.Register(
        nameof(StatusText), typeof(string), typeof(StatusIndicator), new PropertyMetadata(""));
    public string StatusText { get => (string)GetValue(StatusTextProperty); set => SetValue(StatusTextProperty, value); }
}
