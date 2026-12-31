using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Mugu.SharpHMI.Wpf;

/// <summary>主路由与嵌套页签共用点动保护，切页不提交尚未确认的编辑。</summary>
public static class PageNavigation
{
    public static readonly DependencyProperty GuardTabsProperty = DependencyProperty.RegisterAttached(
        "GuardTabs", typeof(bool), typeof(PageNavigation), new PropertyMetadata(false, Attach));

    /// <summary>允许宿主通过页签样式统一选择保护范围。</summary>
    public static void SetGuardTabs(TabControl view, bool value) => view.SetValue(GuardTabsProperty, value);
    /// <summary>读取显式启用状态。</summary>
    public static bool GetGuardTabs(TabControl view) => (bool)view.GetValue(GuardTabsProperty);

    /// <summary>待释放期间禁止销毁点动来源，其他情况下关闭共享输入会话。</summary>
    public static bool TryLeave()
    {
        var host = HmiResources.Current;
        if (host.Jog.HasActive)
        {
            host.Report(host.English ? "Wait for jog release" : "请结束点动并等待释放回执");
            return false;
        }
        Keyboard.Cancel();
        return true;
    }

    /// <summary>在选择改变前拦截用户输入，卸载由 WPF 事件源自身回收。</summary>
    private static void Attach(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var tabs = (TabControl)target;
        tabs.PreviewMouseDown -= Preview;
        tabs.PreviewTouchDown -= Preview;
        tabs.PreviewKeyDown -= KeyDown;
        if (!(bool)args.NewValue) return;
        tabs.PreviewMouseDown += Preview;
        tabs.PreviewTouchDown += Preview;
        tabs.PreviewKeyDown += KeyDown;
    }

    /// <summary>只拦截本层其他标签头，内容里的普通按钮继续接收事件。</summary>
    private static void Preview(object? sender, InputEventArgs e)
    {
        var child = e.OriginalSource as DependencyObject;
        while (child is Visual && child != sender && child is not TabItem)
            child = VisualTreeHelper.GetParent(child);
        if (child is TabItem { IsSelected: false } tab && ItemsControl.ItemsControlFromItemContainer(tab) == sender)
            e.Handled = !TryLeave();
    }

    /// <summary>避免快捷键绕过触屏页签保护。</summary>
    private static void KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && (System.Windows.Input.Keyboard.Modifiers & ModifierKeys.Control) != 0 ||
            e.OriginalSource is TabItem && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)
            e.Handled = !TryLeave();
    }
}

/// <summary>从窗口所在程序集按需装配编译页面，不从外部路径解析 XAML。</summary>
public sealed class ViewSection : ContentControl
{
    public string Route { get; set; } = "";

    /// <summary>页签首次激活时加载，随后由控件自身管理订阅。</summary>
    public ViewSection()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Loaded += (_, _) => Content ??= Open(Window.GetWindow(this).GetType(), Route);
    }

    /// <summary>只接受程序集内的相对资源名。</summary>
    public static FrameworkElement Open(Type owner, string route)
    {
        if (!route.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || route.StartsWith('/') ||
            route.Contains("..") || route.Any(c => !char.IsLetterOrDigit(c) && !"/_.-".Contains(c)))
            throw new ArgumentException("无效页面地址。");
        var uri = new Uri($"/{owner.Assembly.GetName().Name};component/{route}", UriKind.Relative);
        return (FrameworkElement)Application.LoadComponent(uri);
    }
}
