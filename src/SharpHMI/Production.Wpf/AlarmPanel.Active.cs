using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Mugu.SharpHMI.Production;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>只显示本次运行中尚未恢复的告警，缺样时保留活动行。</summary>
public sealed partial class AlarmPanel
{
    public bool ActiveOnly { get; set; }
    public SessionState? State { get; set; }
    public int PageSize { get; set; } = 20;

    /// <summary>沿用框架的触摸滚动和可见期间刷新机制。</summary>
    private UIElement BuildActive()
    {
        listed = [];
        table = Table();
        table.FontSize = 21;
        Status.FontSize = 20;
        var previous = ActionButton(T("上一页", "Previous"), () => ChangeActive(-1));
        var next = ActionButton(T("下一页", "Next"), () => ChangeActive(1));
        foreach (var button in new[] { previous, next })
        {
            button.Height = 70;
            button.Width = 150;
            button.FontSize = 26;
            button.Margin = new(25, 5, 25, 5);
        }
        var footer = Row(previous, next);
        footer.HorizontalAlignment = HorizontalAlignment.Center;
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(Status, Dock.Bottom);
        var body = new DockPanel { Children = { footer, Status, table } };
        return new Border { Background = Brushes.White, CornerRadius = new(12), Margin = new(0, 12, 0, 0), Padding = new(16), Child = body };
    }

    /// <summary>恢复时页数可能收缩，每次翻页都按最新活动事件核对边界。</summary>
    private void ChangeActive(int step)
    {
        page += step;
        Refresh(false);
    }

    /// <summary>只在事件变化时更新表格，防止滚动位置被周期刷新重置。</summary>
    private void RefreshActive(bool tick)
    {
        var alarms = Session.Alarms.Open();
        bool missing = State?.Missing > 0;
        if (PageSize < 1) throw new ArgumentOutOfRangeException(nameof(PageSize));
        var pages = Math.Max(1, (alarms.Count + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 0, pages - 1);
        var count = T($"活动告警 {alarms.Count} 条", $"Active alarms   {alarms.Count}") + $"     {page + 1}/{pages}";
        Inform(missing ? count + T("   ·   告警采样不完整", "   ·   Incomplete samples") : count, missing || alarms.Count > 0);
        var start = page * PageSize;
        var rows = alarms.Skip(start).Take(PageSize).ToArray();
        if (table.Columns.Count > 0 && tick && listed.SequenceEqual(rows)) return;
        listed = rows;
        Rows(table, T("序号|消息|时间|机器", "No.|Message|Time|Machine"),
            rows.Select((x, i) => new[] { (start + i + 1).ToString(), AlarmText.Message(x, English, ResolveMessage),
                x.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), x.Rule.Device }));
        table.Columns[0].Width = 105;
        table.Columns[2].Width = 290;
        table.Columns[3].Width = 180;
    }
}
