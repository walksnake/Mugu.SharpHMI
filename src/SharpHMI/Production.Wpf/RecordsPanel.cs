using System.Windows;
using System.Windows.Controls;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>操作记录、采样、报表、故障码、文件和数据库浏览均走同一个受权数据源。</summary>
public sealed partial class RecordsPanel : ProductionPanel
{
    private const int Size = 30;
    private DataGrid table = null!;
    private ComboBox mode = null!;
    private ComboBox range = null!;
    private ComboBox source = null!;
    private TextBox query = null!;
    private WrapPanel filters = null!;
    private TextBlock pageLabel = null!;
    private string? file;
    private int page;
    private RecordsService Service => Session.Records;

    /// <summary>固定导航区和操作区，数据显示留给可滚动表格。</summary>
    protected override UIElement Build(bool reset)
    {
        if (OperationsOnly) return BuildOperations();
        int index = reset ? Session.CanWrite ? 0 : 1 : mode.SelectedIndex;
        table = Table();
        mode = new ComboBox { Width = 185, ItemsSource = Modes(), SelectedIndex = index };
        pageLabel = Label("", color: Muted);
        filters = new WrapPanel();
        var top = Row(mode, ActionButton(T("刷新", "Refresh"), () => Load(0)),
            ActionButton("‹  " + T("上一页", "Previous"), () => Load(Math.Max(0, page - 1))),
            ActionButton(T("下一页", "Next") + "  ›", () => Load(page + 1)), pageLabel);
        var result = Page(T("历史查询与报表", "Search history and reports"), table, top, filters);
        mode.SelectionChanged += (_, _) => Run(Configure);
        table.SelectionChanged += (_, _) =>
        {
            if (table.SelectedItem is string[] items) Inform(string.Join("   ·   ", items));
        };
        Run(Configure);
        return result;
    }

    /// <summary>模式索引保持固定，切换语言时保留当前分类。</summary>
    private string[] Modes() =>
    [
        T("操作记录", "Operations"), T("数据记录", "Samples"), T("生产报表", "Reports"),
        T("故障码查询", "Faults"), T("文件浏览", "Report files"), T("数据库浏览", "Database")
    ];

    /// <summary>按模式显示所需筛选条件，不提供任意路径或 SQL 输入。</summary>
    private void Configure()
    {
        filters.Children.Clear();
        file = null;
        query = new TextBox { Width = 225 };
        range = new ComboBox { Width = 140, ItemsSource = new[] { "1 h", "8 h", "24 h", "7 d" }, SelectedIndex = 0 };
        source = new ComboBox { Width = 260, ItemsSource = Enum.GetValues<Collection>()
            .Where(x => x != Collection.Accounts).ToArray(), SelectedIndex = 0 };
        UIElement options = mode.SelectedIndex switch
        {
            1 => Row(Label(T("完整点名", "Point name")), query, SearchButton()),
            2 => Row(Label(T("统计时段", "Last")), range, SearchButton(), ActionButton(T("导出报表", "Export CSV"), Export, true)),
            3 => Row(Label(T("代码或关键字", "Code or text")), query, SearchButton()),
            4 => Row(ActionButton(T("读取选中文件", "Read file"), Open, true),
                ActionButton(T("返回文件列表", "File list"), () => { file = null; Load(0); })),
            5 => Row(Label(T("只读数据表", "Read-only table")), source, SearchButton()),
            _ => Label(T("按操作时间倒序，选择一行查看详情。", "Newest first. Select a row for details."), color: Muted)
        };
        filters.Children.Add(options);
        table.ItemsSource = null;
        table.Columns.Clear();
        table.Tag = null;
        Load(0);
    }

    /// <summary>优先回到首屏，避免筛选后误以为没有数据。</summary>
    private Button SearchButton() => ActionButton(T("查询", "Search"), () => Load(0));

    /// <summary>按原生时间区间计算报表输入。</summary>
    private DateTimeOffset Since() => DateTimeOffset.UtcNow.AddHours(-new[] { 1, 8, 24, 168 }[range.SelectedIndex]);

    /// <summary>只回显导出的文件名，实际目录受宿主限制。</summary>
    private void Export() => Inform($"{T("已导出", "Exported")}   {Service.Export(Since())}");

    /// <summary>只允许选中受限目录内现有报表。</summary>
    private void Open()
    {
        if (file != null || table.SelectedItem is not string[] row)
            throw new ProductionException(T("请先选择文件。", "Select a file."));
        file = row[0];
        Load(0);
    }

    /// <summary>先取受限数据，再生成表格，越界时不改变原有选择。</summary>
    private void Load(int next)
    {
        if (!Session.CurrentUser.Enabled) throw new UnauthorizedAccessException(T("请先登录。", "Please sign in."));
        var (titles, rows) = Query(next * Size);
        var items = rows.ToArray();
        if (next > 0 && items.Length == 0) { Inform(T("已到末页。", "End of list.")); return; }
        page = next;
        Rows(table, titles, items);
        pageLabel.Text = $"{T("页", "Page")}  {page + 1}   ·   {items.Length} {T("条", "rows")}";
        Inform(items.Length == 0 ? T("暂无匹配记录。", "No matching records.") :
            T("选择记录查看详情。", "Select a row to view details."));
    }

    /// <summary>按照页面模式选择固定服务，敏感账户表不在候选范围。</summary>
    private (string, IEnumerable<string[]>) Query(int start)
    {
        var key = query.Text.Trim();
        return mode.SelectedIndex switch
        {
            0 => (T("时间|账户|动作|详情", "Time|User|Action|Detail"),
                Service.Operations(Size, start).Select(x => new[] { Stamp(x.Time), x.Actor, ActionName(x.Action), x.Detail })),
            1 => (T("时间|点位|数值|质量", "Time|Point|Value|Quality"),
                Service.Samples(Size, start, key.Length == 0 ? null : key).Select(x => new[]
                { Stamp(x.Time), x.Point, x.Value?.ToString() ?? "—", x.Value.HasValue ? T("有效", "Good") : T("缺失", "Gap") })),
            2 => (T("点位|样本|缺口|最小|最大|平均", "Point|Count|Gaps|Min|Max|Mean"),
                Service.Summary(Since()).Skip(start).Take(Size).Select(x => new[] { x.Point, $"{x.Count}", $"{x.Gaps}",
                    x.Minimum?.ToString() ?? "—", x.Maximum?.ToString() ?? "—", x.Mean?.ToString() ?? "—" })),
            3 => (T("故障码|描述|处理建议", "Code|Description|Remedy"),
                Service.Faults(key, Size, start).Select(x => new[] { x.Code, English ? x.EnglishMessage ?? x.Message : x.Message,
                    English ? x.EnglishRemedy ?? x.Remedy : x.Remedy })),
            4 => Files(start),
            _ => (T("时间|主题|标识|原始内容", "Time|Subject|Key|Data"),
                Service.Browse((Collection)source.SelectedItem, Size, start).Select(x => new[]
                { Stamp(x.Time), x.Subject, x.Key, x.Data }))
        };
    }

    /// <summary>只翻译展示词条，底层审计保留原始操作标识。</summary>
    private string ActionName(string action) => English ? action : action switch
    {
        "AccountIntent" => "准备变更账户", "AccountSaved" => "账户已保存", "Login" => "登录",
        "LoginDenied" => "登录拒绝", "Logout" => "退出登录", "SaveDraft" => "保存草稿",
        "Publish" => "发布版本", "Apply" => "下发配方", "Acknowledge" => "确认告警",
        "NotSent" => "未发送", "Rejected" => "拒绝", "Unknown" => "结果未知",
        "Readback" => "回读一致", "Sending" => "发送中", "Acknowledged" => "协议应答",
        "Effective" => "设备已生效", "ReviewedDifference" => "已核对差异", "ExportIntent" => "准备导出",
        "Export" => "导出报表", "HistoryGap" => "历史记录缺口", _ => action
    };

    /// <summary>文件内容以原始文本只读分页展示，不执行公式或链接。</summary>
    private (string, IEnumerable<string[]>) Files(int offset)
    {
        if (file != null) return (file, Service.ReadFile(file, Size, offset).Select(x => new[] { x }));
        return (T("文件名|字节数|时间", "File|Bytes|Time"),
            Service.Files(Size, offset).Select(x => new[] { x.Name, x.Bytes.ToString(), Stamp(x.Time) }));
    }

    /// <summary>按本地时间显示，不修改 UTC 存储值。</summary>
    private static string Stamp(DateTimeOffset time) => time.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
}
