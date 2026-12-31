using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Mugu.SharpHMI.Wpf;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>与实时列表共享文案及缺样状态，只有文本或尺寸变化才重新滚动。</summary>
public sealed class AlarmTicker : Border
{
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TranslateTransform _offset = new();
    public TimeSpan Period { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>背景、字号和边距由宿主样式决定，隐藏时不遮挡指标。</summary>
    public AlarmTicker()
    {
        ClipToBounds = true;
        Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _text } };
        _text.RenderTransform = _offset;
        Loaded += (_, _) =>
        {
            ProductionResources.Current.State.PropertyChanged += Changed;
            HmiResources.Current.LanguageChanged += Update;
            Update();
        };
        Unloaded += (_, _) =>
        {
            ProductionResources.Current.State.PropertyChanged -= Changed;
            HmiResources.Current.LanguageChanged -= Update;
            _offset.BeginAnimation(TranslateTransform.XProperty, null);
        };
        SizeChanged += (_, _) => Scroll();
    }

    /// <summary>不在后台线程操作控件。</summary>
    private void Changed(object? sender, PropertyChangedEventArgs args) => Update();

    /// <summary>省去不变告警的重复排版。</summary>
    private void Update()
    {
        string summary = ProductionResources.Current.State.Summary(HmiResources.Current.English);
        if (_text.Text == summary && _offset.HasAnimatedProperties) return;
        _text.Text = summary;
        Visibility = summary.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Scroll();
    }

    /// <summary>短消息按固定周期移动，长消息延长时间以完整显示。</summary>
    private void Scroll()
    {
        _offset.BeginAnimation(TranslateTransform.XProperty, null);
        if (_text.Text.Length == 0 || ActualWidth <= 0) return;
        _text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = _text.DesiredSize.Width;
        var duration = TimeSpan.FromSeconds(Period.TotalSeconds * Math.Max(1, width / ActualWidth));
        var scroll = new DoubleAnimation(ActualWidth, Math.Min(0, ActualWidth - width), duration)
            { RepeatBehavior = RepeatBehavior.Forever };
        _offset.BeginAnimation(TranslateTransform.XProperty, scroll);
    }
}
