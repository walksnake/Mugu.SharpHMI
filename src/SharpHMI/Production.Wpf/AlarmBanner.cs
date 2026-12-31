using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>以相同事件集合显示最高优先级的活动或待确认信息。</summary>
public sealed class AlarmBanner : ProductionPanel
{
    public Func<AlarmEvent, bool, string?>? ResolveMessage { get; set; }
    private TextBlock message = null!;
    private Border frame = null!;

    /// <summary>减少视图刷新成本，文本与背景独立更新。</summary>
    protected override UIElement Build(bool reset)
    {
        message = Label("", 15);
        message.TextTrimming = TextTrimming.CharacterEllipsis;
        return frame = new Border { Padding = new Thickness(14, 2, 12, 2), CornerRadius = new CornerRadius(7), Child = message };
    }

    /// <summary>质量未知必须优先于正常状态展示。</summary>
    protected override void Refresh(bool tick)
    {
        var open = Session.Alarms.Open();
        var first = open.FirstOrDefault();
        var error = Session.StorageError;
        bool warn = error != null || first != null;
        frame.Background = warn ? Brushes.SeaShell : Brushes.Honeydew;
        message.Foreground = warn ? Alert : Teal;
        message.Text = error ?? (first == null ? T("当前无待处理告警", "No outstanding alarms") :
            $"{open.Count}  ·  {first.Rule.Device}    {AlarmText.Message(first, English, ResolveMessage)}    {AlarmText.State(first, English)}");
    }
}

/// <summary>使用原始键和状态在显示时翻译，历史记录无需改写。</summary>
internal static class AlarmText
{
    /// <summary>项目未提供对应资源时显示原始键。</summary>
    public static string Message(AlarmEvent alarm, bool en, Func<AlarmEvent, bool, string?>? resolver = null) =>
        resolver?.Invoke(alarm, en) ?? alarm.Rule.MessageKey switch
    {
        "TankBHigh" => en ? "Tank B level high" : "B 罐液位过高",
        "Link" => en ? "Link lost" : "通信中断",
        _ => alarm.Rule.MessageKey
    };

    /// <summary>恢复和确认分别显示，断线时不伪造已恢复。</summary>
    public static string State(AlarmEvent alarm, bool en)
    {
        string source = alarm.Unknown ? en ? "Unknown" : "来源未知" :
            alarm.Active ? en ? "Active" : "活动" : en ? "Cleared" : "已恢复";
        if (!alarm.Rule.RequireAck) return source;
        var ack = alarm.Acknowledged.HasValue ? en ? "Ack" : "已确认" : en ? "Pending" : "未确认";
        return $"{source} · {ack}";
    }
}
