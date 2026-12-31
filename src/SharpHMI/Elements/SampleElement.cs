using System.Collections;
using System.Collections.Specialized;
using System.Windows;

namespace Mugu.SharpHMI.Wpf;

/// <summary>集合变化通过弱事件转发，图表卸载与页面回收不影响采集源。</summary>
public abstract class SampleElement<T> : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(SampleElement<T>), new PropertyMetadata(null, SourceChanged));

    public IEnumerable? ItemsSource { get => (IEnumerable?)GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }

    /// <summary>只关注与当前图表关联的列表。</summary>
    private static void SourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs change)
    {
        var chart = (SampleElement<T>)sender;
        if (change.OldValue is INotifyCollectionChanged before)
            CollectionChangedEventManager.RemoveHandler(before, chart.Changed);
        if (change.NewValue is INotifyCollectionChanged after)
            CollectionChangedEventManager.AddHandler(after, chart.Changed);
        chart.Refresh();
    }

    /// <summary>多次更新可由 WPF 同帧合并。</summary>
    private void Changed(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

    /// <summary>绑定源应在 UI 线程更新或以不可变快照替换。</summary>
    protected virtual void Refresh() => InvalidateVisual();

    /// <summary>过滤空引用，保持模型中的原始配对顺序。</summary>
    protected IEnumerable<T> Items => ItemsSource?.OfType<T>() ?? [];
}
