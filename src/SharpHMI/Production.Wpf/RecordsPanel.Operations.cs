using System.Windows;
using System.Windows.Controls;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>系统页仅允许按现有角色查询本机操作审计。</summary>
public sealed partial class RecordsPanel
{
    public bool OperationsOnly { get; set; }

    /// <summary>在身份切换时重建表格，避免暴露上一用户的记录。</summary>
    private UIElement BuildOperations()
    {
        table = Table();
        table.FontSize = 19;
        table.SelectionChanged += (_, _) =>
        {
            if (table.SelectedItem is string[] row) Inform(string.Join("   ·   ", row));
        };
        LoadOperations(0);
        return Page("本机操作审计", table, Row(ActionButton("刷新", () => LoadOperations(0)),
            ActionButton("上一页", () => LoadOperations(Math.Max(0, page - 1))), ActionButton("下一页", () => LoadOperations(page + 1))));
    }

    /// <summary>通过框架服务复核权限，末页之后保留当前结果。</summary>
    private void LoadOperations(int page)
    {
        var records = Session.Records.Operations(Size, page * Size);
        if (page > 0 && records.Count == 0) { Inform("已到最后一页"); return; }
        this.page = page;
        Rows(table, "操作时间|账户|动作|详情", records.Select(x => new[]
            { x.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), x.Actor, x.Action, x.Detail }));
        table.Columns[0].Width = 245;
        table.Columns[1].Width = 165;
        table.Columns[2].Width = 205;
        Inform($"第 {page + 1} 页   ·   选择一行查看完整记录");
    }
}
