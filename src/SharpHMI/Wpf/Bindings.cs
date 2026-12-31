using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;

namespace Mugu.SharpHMI.Wpf;

/// <summary>直接派生原生绑定，支持普通属性、样式和 DataTrigger 延迟模板。</summary>
public abstract class HmiBinding : Binding
{
    /// <summary>显式数据源不改变宿主 DataContext。</summary>
    protected HmiBinding(string kind, string id) : base("Text")
    {
        Mode = BindingMode.OneWay;
        Converter = TargetValue.Instance;
        Source = DesignerProperties.GetIsInDesignMode(new DependencyObject()) ?
            new ViewValue() : HmiResources.Current.Views.Source(kind, id);
    }

    public string Field { get => Path.Path; set => Path = new PropertyPath(value); }
}

/// <summary>点位统一存放为对象，数值型依赖属性需要显式转换。触发器保留原始类型。</summary>
internal sealed class TargetValue : IValueConverter
{
    public static readonly TargetValue Instance = new();

    /// <summary>仅对确定的数值目标转换，模板中的布尔比较保持原样。</summary>
    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        if (targetType == typeof(string) && value != null) return System.Convert.ToString(value, culture);
        if (targetType != typeof(double) && targetType != typeof(double?)) return value;
        if (value == null || value is string) return DependencyProperty.UnsetValue;
        return System.Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>读绑定不允许通过反向更新写入 PLC。</summary>
    public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>点位强类型值、格式化文本、时间和质量。</summary>
public sealed class ReadExtension(string id) : HmiBinding("Read", id);
/// <summary>独立于点位质量的设备状态。</summary>
public sealed class ConnectionExtension(string id) : HmiBinding("Connection", id);
/// <summary>单目标写入结果。</summary>
public sealed class WriteResultExtension(string id) : HmiBinding("WriteResult", id);
/// <summary>运行时翻译。</summary>
public sealed class TrExtension(string id) : HmiBinding("Tr", id);

/// <summary>按钮委托给应用级操作服务，不捕获窗口对象。</summary>
public abstract class ActionExtension(string action, string? bit) : MarkupExtension, ICommand
{
    private bool _busy;
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    /// <summary>同一模板可复用无页面状态的命令。</summary>
    public override object ProvideValue(IServiceProvider serviceProvider) => this;

    /// <summary>操作期间与无权限时禁用按钮。</summary>
    public bool CanExecute(object? parameter) => !_busy && !DesignerProperties.GetIsInDesignMode(new DependencyObject())
        && HmiResources.Current.Engine.CanRequest(action, bit);

    /// <summary>捕获输入异常并交给宿主提示，避免 Dispatcher 崩溃。</summary>
    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        var host = HmiResources.Current;
        _busy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var ticket = host.Engine.Preview(action, parameter, bit, host.Views.Culture);
            var confirmed = !ticket.Confirm || (host.ConfirmWrite ?? Confirm)(ticket);
            var result = await host.Engine.SubmitAsync(ticket, confirmed);
            if (confirmed && result.State is WriteState.NotSent or WriteState.Rejected or WriteState.Unknown)
                Report(host, result.Detail);
        }
        catch (Exception e) { Report(host, e.Message); }
        finally { _busy = false; CommandManager.InvalidateRequerySuggested(); }
    }

    /// <summary>默认确认框清楚标注原始设备目标，触屏可直接选择。</summary>
    private static bool Confirm(WriteTicket ticket) => MessageBox.Show(
        $"{ticket.Target}\n{ticket.Original ?? "—"}   →   {ticket.Value}", "确认写入 / Confirm",
        MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    /// <summary>宿主可提供适合全屏布局的错误栏。</summary>
    private static void Report(HmiResources host, string message)
    {
        if (host.ReportError is { } report) report(message);
        else MessageBox.Show(message, "SharpHMI", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

/// <summary>置位固定布尔目标。</summary>
public sealed class SetExtension(string target) : ActionExtension("Set", target);
/// <summary>复位固定布尔目标。</summary>
public sealed class ResetExtension(string target) : ActionExtension("Reset", target);
/// <summary>由全局动作定义解析并确认输入。</summary>
public sealed class InvokeExtension(string action) : ActionExtension(action, null);
