using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Link = Mugu.SharpHMI.Wpf.Declarations.Point;

namespace Mugu.SharpHMI.Wpf;

/// <summary>每个已加载控件共用一次采集通知，不占用宿主数据上下文。</summary>
internal sealed class PointPresenter : IDisposable
{
    private readonly FrameworkElement _view;
    private readonly string _key;
    private HmiResources? _host;
    private PointCommands? _commands;
    private ActionRule? _rule;
    private InlineNumberPad? _pad;
    private string? _id;
    private string? _groupType;
    private long _editingIdentity;
    private bool _submitting;

    /// <summary>等资源和父级作用域已确定再绑定。</summary>
    internal PointPresenter(FrameworkElement view)
    {
        _view = view;
        _key = Link.GetKey(view);
        view.Loaded += Loaded;
        view.Unloaded += Unloaded;
        if (view.IsLoaded) Loaded(null, null);
    }

    /// <summary>只读站保留显示配置，未登记动作始终禁用。</summary>
    private void Loaded(object? sender, RoutedEventArgs? args)
    {
        if (_host != null) return;
        _host = HmiResources.Current;
        var kind = Link.GetAction(_view);
        var scope = Link.GetScope(_view);
        var point = _host.Catalog.Points.GetValueOrDefault(_key);
        if (_view is GroupButton group) PrepareGroup(group, point);
        if (_view.ToolTip == null && point != null) _view.ToolTip = $"{_key}   {_host.AddressOf(point)}";
        _id = _host.Engine.ActionId(_key, kind, scope);
        _rule = _id != null ? _host.Engine.Rule(_id) : point?.Actions?.FirstOrDefault(r => r.Kind == kind && r.Scope == scope);
        if (_id != null)
        {
            _commands = new(_view, _host, _id, Refresh);
            _commands.Attach();
        }
        if (kind == "Edit" && _view is TextBox field)
        {
            field.IsReadOnly = true;
            field.PreviewTouchDown += Edit;
            field.PreviewMouseLeftButtonDown += Edit;
        }
        _host.Refreshed += Sync;
        Refresh();
    }

    /// <summary>内存站初值、协议反馈和 XAML 字面量都按同一点型比较，包括只读站。</summary>
    private void PrepareGroup(GroupButton group, PointDefinition? point)
    {
        _groupType = point?.Type ?? _host!.Devices.SelectMany(d =>
            d.Tags.Where(t => d.Id + "." + t.Id == _key)).SingleOrDefault()?.Type;
        if (_groupType == null) return;
        foreach (var option in group.Children.OfType<SelectableButton>())
            GroupButton.SetValue(option, PointValues.ConvertTo(GroupButton.GetValue(option)!, _groupType));
    }

    /// <summary>使用当前帧恢复反馈，旧页面卸载后不再处理通知。</summary>
    private void Refresh()
    {
        if (_host != null) Sync(_host.Engine.Snapshot);
    }

    /// <summary>在途点动不能因自身占用目标而释放，条件和质量变化仍终止按压。</summary>
    private void Sync(IReadOnlyDictionary<string, Sample> frame)
    {
        if (_pad != null && _editingIdentity != _host?.Engine.IdentityVersion) _pad.Cancel();
        var raw = frame.GetValueOrDefault(_key)?.ValidValue;
        var gate = _rule?.Condition;
        var condition = gate == null ? null : frame.GetValueOrDefault(gate)?.ValidValue;
        bool permitted = gate == null || Equals(condition, _rule!.Expected);
        if (_rule?.Hide == true) _view.SetCurrentValue(UIElement.VisibilityProperty,
            permitted ? Visibility.Visible : Visibility.Collapsed);
        if (Link.GetAction(_view).Length != 0)
        {
            bool allowed = raw != null && permitted &&
                (_commands?.Holding == true || _submitting || _commands?.Allowed() == true);
            Link.SetCanOperate(_view, allowed);
            _view.SetCurrentValue(UIElement.IsEnabledProperty, allowed);
        }
        if (_pad?.Editor == _view) return;
        var divisor = _rule?.Divisor ?? Link.GetDivisor(_view);
        if (divisor != 1 && raw != null) raw = Convert.ToDecimal(raw) / divisor;
        if (Link.GetUseTag(_view)) _view.SetCurrentValue(FrameworkElement.TagProperty, gate == null ? raw : condition);
        Link.SetActive(_view, raw is true);
        Display(raw);
    }

    /// <summary>保留原生绑定、模板和未知灯态。</summary>
    private void Display(object? raw)
    {
        string Text() => raw is IFormattable value ? value.ToString(Link.GetFormat(_view), null) : raw?.ToString() ?? "—";
        switch (_view)
        {
            case TextBox field when field.Text != Text(): field.SetCurrentValue(TextBox.TextProperty, Text()); break;
            case TextBlock text when !Link.GetUseTag(text): text.SetCurrentValue(TextBlock.TextProperty, Text()); break;
            case Label label when !Link.GetUseTag(label): label.SetCurrentValue(ContentControl.ContentProperty, Text()); break;
            case StatusIndicator lamp: lamp.State = raw as bool?; break;
            case SelectableButton button: button.Selected = raw is true; break;
            case GroupButton group:
                group.SelectedValue = raw == null || _groupType == null ? null : PointValues.ConvertTo(raw, _groupType);
                break;
        }
    }

    /// <summary>显式编辑在触摸按下时就打开，兼容鼠标不会重置草稿。</summary>
    private void Edit(object? sender, InputEventArgs args)
    {
        args.Handled = true;
        if (_host == null || _view is not TextBox field || _id == null || _commands?.Allowed() != true ||
            _pad != null || _host.Jog.HasActive || !field.IsVisible || !field.IsEnabled) return;
        var pad = InlineNumberPad.Find(field);
        if (pad == null) { _host.Report("请在同一窗口放置 InlineNumberPad"); return; }
        var session = new PointEditSession(_host.Engine, _key, _id, _rule!);
        _editingIdentity = _host.Engine.IdentityVersion;
        _pad = pad;
        if (!pad.Open(field, async text =>
        {
            _submitting = true;
            try { await session.CommitAsync(text); }
            finally { if (_pad?.Editor == field) _submitting = false; }
        }, () => { _pad = null; _submitting = false; Refresh(); }, _host.Report)) _pad = null;
    }

    /// <summary>回收控件时不保留上一操作员的草稿或订阅。</summary>
    private void Unloaded(object? sender, RoutedEventArgs? args)
    {
        if (_host == null) return;
        _host.Refreshed -= Sync;
        _host = null;
        _view.PreviewTouchDown -= Edit;
        _view.PreviewMouseLeftButtonDown -= Edit;
        _pad?.Cancel();
        _commands?.Detach();
        _commands = null;
    }

    /// <summary>改键时解除旧控件的加载事件。</summary>
    public void Dispose()
    {
        Unloaded(null, null);
        _view.Loaded -= Loaded;
        _view.Unloaded -= Unloaded;
    }
}
