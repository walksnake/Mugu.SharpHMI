using System.Windows;
using System.Windows.Controls;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>活动与历史模式分别保留确认语义，消息重排后按事件 ID 定位。</summary>
public sealed partial class AlarmPanel : ProductionPanel
{
    public Func<AlarmEvent, bool, string?>? ResolveMessage { get; set; }
    private DataGrid table = null!;
    private TextBlock info = null!;
    private Button acknowledge = null!;
    private TextBox station = null!;
    private ComboBox severity = null!;
    private ComboBox period = null!;
    private bool history;
    private int page;
    private IReadOnlyList<AlarmEvent> listed = [];
    private const int Size = 25;

    /// <summary>确认动作与列表选择独立，避免误触。</summary>
    protected override UIElement Build(bool reset)
    {
        if (reset) { history = false; page = 0; }
        if (ActiveOnly) return BuildActive();
        table = Table();
        listed = [];
        info = Label("", color: Muted);
        station = new TextBox { Width = 105 };
        severity = new ComboBox { Width = 125, ItemsSource = new[] { T("全部级别", "All levels"), "High", "Warning" }, SelectedIndex = 0 };
        period = new ComboBox { Width = 125, ItemsSource = new[] { T("全部时间", "All time"), "24 h", "7 d" }, SelectedIndex = 0 };
        acknowledge = ActionButton(T("确认选中告警", "Acknowledge"), Confirm, true);
        table.SelectionChanged += (_, _) => ShowDetail();
        var mode = Row(ActionButton(T("活动与待确认", "Open"), () => Change(false)),
            ActionButton(T("历史归档", "Archived"), () => Change(true)), acknowledge, info);
        var filter = Row(Label(T("站点", "Station")), station, severity, period,
            ActionButton(T("查询", "Search"), () => Change(history)),
            ActionButton("‹  " + T("上一页", "Back"), () => Load(Math.Max(0, page - 1))),
            ActionButton(T("下一页", "Next") + "  ›", () => Load(page + 1)));
        return Page(T("事件查询与确认", "Find and acknowledge events"), table, mode, filter);
    }

    /// <summary>历史按需查询，活动事件由应用级服务持续评估。</summary>
    protected override void Refresh(bool tick)
    {
        if (ActiveOnly) { RefreshActive(tick); return; }
        if (!history || !tick) Load(page);
    }

    /// <summary>切换模式后不沿用不同列表的选择。</summary>
    private void Change(bool showHistory)
    {
        history = showHistory;
        table.SelectedIndex = -1;
        Load(0);
    }

    /// <summary>使用稳定标识核对选中项，刷新时不滚回列表顶部。</summary>
    private void Load(int nextPage)
    {
        string? device = string.IsNullOrWhiteSpace(station.Text) ? null : station.Text.Trim();
        string? level = severity.SelectedIndex > 0 ? severity.SelectedItem.ToString() : null;
        DateTimeOffset? since = period.SelectedIndex > 0 ? DateTimeOffset.UtcNow.AddDays(period.SelectedIndex == 1 ? -1 : -7) : null;
        var rows = history ? Session.Alarms.History(Size, nextPage * Size, device, level, since) :
            Session.Alarms.Open().Where(x => (device == null || x.Rule.Device == device) &&
                (level == null || x.Rule.Severity == level) && (!since.HasValue || x.Time >= since))
                .Skip(nextPage * Size).Take(Size).ToArray();
        if (rows.Count == 0 && nextPage > 0) { if (nextPage == page) Load(0); return; }
        page = nextPage;
        info.Text = $"{(history ? T("历史归档", "Archived") : T("待处理", "Open"))}  ·  {T("页", "Page")} {page + 1}  ·  {rows.Count} {T("条", "rows")}";
        acknowledge.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        if (listed.SequenceEqual(rows) && table.Columns.Count > 0) return;
        var selected = Selected()?.Id;
        listed = rows;
        Rows(table, T("发生时间|站点|级别|消息|状态|确认人", "Started|Station|Level|Message|State|Operator"),
            rows.Select(x => new[] { Stamp(x.Time), x.Rule.Device, x.Rule.Severity,
                AlarmText.Message(x, English, ResolveMessage), AlarmText.State(x, English), x.Operator ?? "—" }));
        table.SelectedIndex = rows.ToList().FindIndex(x => x.Id == selected);
        ShowDetail();
    }

    /// <summary>不使用列表行号作为确认凭据。</summary>
    private AlarmEvent? Selected() => listed.ElementAtOrDefault(table.SelectedIndex);

    /// <summary>补充状态变化时间和阈值信息。</summary>
    private void ShowDetail()
    {
        var item = Selected();
        acknowledge.IsEnabled = item is { Acknowledged: null, Rule.RequireAck: true } && Session.CanWrite;
        if (item == null)
        {
            Inform(listed.Count == 0 ? T("无匹配告警", "No matching alarms") : T("选择一行查看详情", "Select an alarm"));
            return;
        }
        Inform($"{item.Rule.Id} · {T("发生值 / 阈值", "Value / Limit")} {item.Value} / {item.Limit}   " +
            $"{T("确认", "Ack")} {Stamp(item.Acknowledged)}   {T("恢复", "Cleared")} {Stamp(item.Recovered)}");
    }

    /// <summary>必须使用操作员所见状态的序号提交确认。</summary>
    private void Confirm()
    {
        var selected = Selected() ?? throw new ProductionException(T("请选择告警", "Select an alarm"));
        Session.Alarms.Acknowledge(selected.Id, selected.Sequence);
        Load(page);
        Inform(T("已确认，条件恢复由设备数据决定。", "Acknowledged. Clearance depends on new samples."));
    }

    /// <summary>显示本地时间并保留未发生状态。</summary>
    private static string Stamp(DateTimeOffset? time) => time?.LocalDateTime.ToString("MM-dd HH:mm:ss") ?? "—";
}
