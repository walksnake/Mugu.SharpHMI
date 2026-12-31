using System.Windows;

namespace Mugu.SharpHMI.Wpf.Declarations;

/// <summary>把原生控件接到共享视图和登记动作，保留页面自己的数据上下文。</summary>
public static class Point
{
    private static readonly DependencyProperty PresenterProperty = DependencyProperty.RegisterAttached(
        "Presenter", typeof(PointPresenter), typeof(Point));

    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(Point), new FrameworkPropertyMetadata("", Connect));
    /// <summary>读取点名。</summary>
    public static string GetKey(DependencyObject view) => (string)view.GetValue(KeyProperty);
    /// <summary>设置点名并重新解析视图。</summary>
    public static void SetKey(DependencyObject view, string value) => view.SetValue(KeyProperty, value);

    public static readonly DependencyProperty ActionProperty = DependencyProperty.RegisterAttached(
        "Action", typeof(string), typeof(Point), new FrameworkPropertyMetadata("", Connect));
    /// <summary>读取登记操作类型。</summary>
    public static string GetAction(DependencyObject view) => (string)view.GetValue(ActionProperty);
    /// <summary>设置登记操作类型并重新解析视图。</summary>
    public static void SetAction(DependencyObject view, string value) => view.SetValue(ActionProperty, value);

    public static readonly DependencyProperty ScopeProperty = DependencyProperty.RegisterAttached(
        "Scope", typeof(string), typeof(Point), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.Inherits, Connect));
    /// <summary>读取动作作用域。</summary>
    public static string GetScope(DependencyObject view) => (string)view.GetValue(ScopeProperty);
    /// <summary>设置动作作用域并重新解析视图。</summary>
    public static void SetScope(DependencyObject view, string value) => view.SetValue(ScopeProperty, value);

    public static readonly DependencyProperty FormatProperty = DependencyProperty.RegisterAttached(
        "Format", typeof(string), typeof(Point), new FrameworkPropertyMetadata("", Connect));
    /// <summary>读取显示格式。</summary>
    public static string GetFormat(DependencyObject view) => (string)view.GetValue(FormatProperty);
    /// <summary>设置显示格式并重新解析视图。</summary>
    public static void SetFormat(DependencyObject view, string value) => view.SetValue(FormatProperty, value);

    public static readonly DependencyProperty DivisorProperty = DependencyProperty.RegisterAttached(
        "Divisor", typeof(decimal), typeof(Point), new FrameworkPropertyMetadata(1m, Connect));
    /// <summary>读取显示除数。</summary>
    public static decimal GetDivisor(DependencyObject view) => (decimal)view.GetValue(DivisorProperty);
    /// <summary>设置显示除数并重新解析视图。</summary>
    public static void SetDivisor(DependencyObject view, decimal value) => view.SetValue(DivisorProperty, value);

    public static readonly DependencyProperty UseTagProperty = DependencyProperty.RegisterAttached(
        "UseTag", typeof(bool), typeof(Point), new FrameworkPropertyMetadata(false, Connect));
    /// <summary>读取兼容现有模板的反馈。</summary>
    public static bool GetUseTag(DependencyObject view) => (bool)view.GetValue(UseTagProperty);
    /// <summary>设置兼容现有模板的反馈并重新解析视图。</summary>
    public static void SetUseTag(DependencyObject view, bool value) => view.SetValue(UseTagProperty, value);

    private static readonly DependencyPropertyKey ActiveKey = DependencyProperty.RegisterAttachedReadOnly(
        "Active", typeof(bool), typeof(Point), new PropertyMetadata(false));
    public static readonly DependencyProperty ActiveProperty = ActiveKey.DependencyProperty;
    /// <summary>允许模板只读访问按钮反馈状态。</summary>
    public static bool GetActive(DependencyObject view) => (bool)view.GetValue(ActiveProperty);
    /// <summary>仅由框架更新按钮反馈状态。</summary>
    internal static void SetActive(DependencyObject view, bool value) => view.SetValue(ActiveKey, value);

    private static readonly DependencyPropertyKey CanOperateKey = DependencyProperty.RegisterAttachedReadOnly(
        "CanOperate", typeof(bool), typeof(Point), new PropertyMetadata(false));
    public static readonly DependencyProperty CanOperateProperty = CanOperateKey.DependencyProperty;
    /// <summary>允许模板只读访问当前操作许可。</summary>
    public static bool GetCanOperate(DependencyObject view) => (bool)view.GetValue(CanOperateProperty);
    /// <summary>仅由框架更新当前操作许可。</summary>
    internal static void SetCanOperate(DependencyObject view, bool value) => view.SetValue(CanOperateKey, value);

    private static readonly DependencyPropertyKey IsPendingKey = DependencyProperty.RegisterAttachedReadOnly(
        "IsPending", typeof(bool), typeof(Point), new PropertyMetadata(false));
    public static readonly DependencyProperty IsPendingProperty = IsPendingKey.DependencyProperty;
    /// <summary>允许模板只读访问在途状态。</summary>
    public static bool GetIsPending(DependencyObject view) => (bool)view.GetValue(IsPendingProperty);
    /// <summary>仅由框架更新在途状态。</summary>
    internal static void SetIsPending(DependencyObject view, bool value) => view.SetValue(IsPendingKey, value);

    /// <summary>附加属性的写入顺序不应影响加载，替换点名先释放旧订阅。</summary>
    private static void Connect(DependencyObject item, DependencyPropertyChangedEventArgs args)
    {
        if (item is not FrameworkElement view || System.ComponentModel.DesignerProperties.GetIsInDesignMode(view)) return;
        if (item.GetValue(PresenterProperty) is PointPresenter old) old.Dispose();
        item.ClearValue(PresenterProperty);
        if (GetKey(item).Length > 0) item.SetValue(PresenterProperty, new PointPresenter(view));
    }
}
