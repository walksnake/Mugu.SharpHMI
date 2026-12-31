using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Mugu.SharpHMI.WpfTests;

/// <summary>让真实控件模板和列表容器运行在应用调度线程上。</summary>
public partial class Probe : Window
{
    /// <summary>宿主保留自己的数据上下文，点位绑定无权覆盖。</summary>
    public Probe(object context)
    {
        DataContext = context;
        InitializeComponent();
        Rows.ItemsSource = Enumerable.Range(0, 200).ToArray();
        Show();
        UpdateLayout();
    }

    public string Display => ((TextBlock)View.Template.FindName("Value", View)).Text;
    public Color Indicator => ((SolidColorBrush)Lamp.Background).Color;

    /// <summary>强制容器回收后核对行上下文和全局绑定同时成立。</summary>
    public bool HasRow(int index, string value)
    {
        Rows.ScrollIntoView(index);
        Rows.UpdateLayout();
        if (Rows.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem item) return false;
        var text = FindText(item);
        return text?.Text == value && Equals(text.Tag, index);
    }

    /// <summary>从模板生成后的可视树定位具体正在显示的文本。</summary>
    private static TextBlock? FindText(DependencyObject parent)
    {
        if (parent is TextBlock text) return text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var match = FindText(VisualTreeHelper.GetChild(parent, i));
            if (match != null) return match;
        }
        return null;
    }
}
