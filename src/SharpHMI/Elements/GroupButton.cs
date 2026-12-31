using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Mugu.SharpHMI.Wpf;

/// <summary>组只维护直接子项的高亮，不能用用户意图覆盖真实反馈。</summary>
public class GroupButton : UniformGrid
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.RegisterAttached(
        "Value", typeof(object), typeof(GroupButton), new PropertyMetadata(null, OnValue));
    /// <summary>使用稳定值而非本地化文本比较选项。</summary>
    public static object? GetValue(DependencyObject item) => item.GetValue(ValueProperty);
    /// <summary>为直接子项设置候选值，零是合法选项。</summary>
    public static void SetValue(DependencyObject item, object value) => item.SetValue(ValueProperty, value);

    public static readonly DependencyProperty SelectedValueProperty = DependencyProperty.Register(
        nameof(SelectedValue), typeof(object), typeof(GroupButton), new PropertyMetadata(null, Refresh));
    public object? SelectedValue { get => (object?)GetValue(SelectedValueProperty); set => SetValue(SelectedValueProperty, value); }

    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
        nameof(Command), typeof(ICommand), typeof(GroupButton), new PropertyMetadata(null));
    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    public static readonly DependencyProperty IsPendingProperty = DependencyProperty.Register(
        nameof(IsPending), typeof(bool), typeof(GroupButton), new PropertyMetadata(false));
    public bool IsPending { get => (bool)GetValue(IsPendingProperty); set => SetValue(IsPendingProperty, value); }

    /// <summary>导航组可重进当前页，设备选项默认不重复发送。</summary>
    public bool AllowReselect { get; set; }

    /// <summary>在布局就绪后验证，允许 XAML 初始化时先添加控件再赋值。</summary>
    public GroupButton()
    {
        Rows = 1;
        Loaded += (_, _) => Update();
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(Request));
    }

    /// <summary>显隐和动态增删不能留下过期高亮。</summary>
    protected override void OnVisualChildrenChanged(DependencyObject added, DependencyObject removed)
    {
        base.OnVisualChildrenChanged(added, removed);
        if (removed is SelectableButton old) old.IsVisibleChanged -= Visible;
        if (added is SelectableButton item) item.IsVisibleChanged += Visible;
        if (IsLoaded) Update();
    }

    /// <summary>隐藏选项不保留高亮。</summary>
    private void Visible(object sender, DependencyPropertyChangedEventArgs e) => Update();
    /// <summary>外部反馈变化时重算本组显示。</summary>
    private static void Refresh(DependencyObject sender, DependencyPropertyChangedEventArgs e) => ((GroupButton)sender).Update();

    /// <summary>值变更不发起导航。</summary>
    private static void OnValue(DependencyObject item, DependencyPropertyChangedEventArgs e)
    {
        if (item is SelectableButton { Parent: GroupButton group }) group.Update();
    }

    /// <summary>空值和零值分开，重复键在装配时拒绝。</summary>
    private void Update()
    {
        var keys = new HashSet<object>();
        foreach (var item in Children.OfType<SelectableButton>())
        {
            var key = GetValue(item);
            if (key != null && !keys.Add(key)) throw new InvalidOperationException($"按钮组选项重复 {key}");
            item.SetCurrentValue(SelectableButton.SelectedProperty, key != null && item.IsVisible && Equals(key, SelectedValue));
        }
    }

    /// <summary>等待反馈、不可见、重复选择时不下发第二个请求。</summary>
    private void Request(object sender, RoutedEventArgs args)
    {
        if (args.OriginalSource is not SelectableButton item || item.Parent != this || !item.IsVisible ||
            !item.IsEnabled || item.Selected && !AllowReselect || IsPending || GetValue(item) is not { } key) return;
        if (Command?.CanExecute(key) == true) Command.Execute(key);
    }
}
