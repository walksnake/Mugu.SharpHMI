using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Mugu.SharpHMI.Wpf;

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>一个视图一份编辑缓冲，显式保存、发布、预览、确认与查询。</summary>
public sealed class RecipePanel : ProductionPanel
{
    private DataGrid table = null!;
    private TextBox name = null!;
    private ComboBox versions = null!;
    private ComboBox definitions = null!;
    private WrapPanel fields = null!;
    private Button confirm = null!;
    private Button publish = null!;
    private Button accept = null!;
    private IReadOnlyList<TargetResult> results = [];
    private readonly Dictionary<string, TextBox> inputs = [];
    private RecipePreview? preview;
    private int edit;
    private string SelectedId => (string)definitions.SelectedItem;
    private Recipe Selected => versions.SelectedItem as Recipe ??
        throw new ProductionException(T("请先选择已发布版本。", "Select a published version."));

    /// <summary>语言切换不重新解释半成品输入，确认票据必须重新生成。</summary>
    protected override UIElement Build(bool reset)
    {
        var preserve = !reset && inputs.Count != 0;
        var keep = inputs.ToDictionary(x => x.Key, x => x.Value.Text);
        var title = name?.Text;
        var current = preserve ? SelectedId : null;
        table = Table();
        name = new TextBox { Width = 175 };
        name.TextChanged += (_, _) => Invalidate();
        fields = new WrapPanel();
        definitions = new ComboBox { ItemsSource = Session.Recipes.Definitions, Width = 145 };
        definitions.SelectedIndex = 0;
        if (current != null) definitions.SelectedItem = current;
        definitions.SelectionChanged += (_, _) => Run(() => Load(false));
        versions = new ComboBox { Width = 240, DisplayMemberPath = "Name" };
        versions.SelectionChanged += (_, _) => InvalidatePreview();
        var page = LayoutPage();
        Load(preserve);
        if (preserve)
        {
            name.Text = title;
            foreach (var pair in keep) inputs[pair.Key].Text = pair.Value;
        }
        return page;
    }

    /// <summary>限制多字段编辑区域高度，为下发预览保留可触摸空间。</summary>
    private UIElement LayoutPage()
    {
        var top = Row(Label(T("定义", "Schema")), definitions, Label(T("名称", "Name")), name,
            ActionButton(T("重载草稿", "Reload"), () => Load(false)),
            ActionButton(T("保存草稿", "Save draft"), Save, true),
            publish = ActionButton(T("发布版本", "Publish"), Publish));
        var middle = Row(Label(T("版本", "Version")), versions,
            ActionButton(T("还原至草稿", "Restore"), Restore), ActionButton(T("预览差异", "Preview"), Preview),
            confirm = AsyncButton(T("确认下发", "Apply"), Apply, true));
        accept = ActionButton(T("确认选中差异", "Accept difference"), AcceptDifference);
        accept.Visibility = Visibility.Collapsed;
        var tools = Row(ActionButton(T("版本列表", "Versions"), VersionTable),
            ActionButton(T("下发结果", "Results"), () => Results(Session.Recipes.Results())),
            AsyncButton(T("核对未决请求", "Reconcile"), Reconcile), accept);
        var area = new ScrollViewer { Content = fields, MaxHeight = 102,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.VerticalOnly };
        return Page(T("编辑与下发", "Edit and apply"), table, top, area, middle, tools);
    }

    /// <summary>切换定义时重建输入控件，原生文本框启用十进制键盘。</summary>
    private void Load(bool preserve)
    {
        Invalidate();
        if (definitions.SelectedIndex < 0) { Inform(T("未注册配方", "No recipe schema")); return; }
        var draft = Session.CanWrite ? Session.Recipes.Draft(SelectedId) : null;
        if (!preserve) edit = draft?.Edit ?? 0;
        name.Text = draft?.Name ?? T("标准批次", "Standard");
        fields.Children.Clear();
        inputs.Clear();
        foreach (var field in Session.Recipes.Definition(SelectedId).Fields)
        {
            var input = new TextBox { Width = 120 };
            Keyboard.SetLayout(input, KeyboardLayout.Decimal);
            if (draft != null && draft.Values.TryGetValue(field.Id, out var value)) input.Text = value.ToString();
            input.TextChanged += (_, _) => Invalidate();
            inputs.Add(field.Id, input);
            fields.Children.Add(Label(English ? field.EnglishLabel ?? field.Label : field.Label));
            fields.Children.Add(input);
            fields.Children.Add(Label($"{field.Unit}    {field.Minimum}–{field.Maximum}", color: Muted));
        }
        publish.IsEnabled = draft != null && !preserve;
        VersionTable();
        Inform(T("保存和发布只修改本机数据，预览后才能下发。", "Saving and publishing are local. Preview before applying."));
    }

    /// <summary>任何文本改动都撤销当前页面上的发布和下发许可。</summary>
    private void Invalidate()
    {
        publish.IsEnabled = false;
        InvalidatePreview();
    }

    /// <summary>版本改变时废弃旧预览，避免确认错误的版本。</summary>
    private void InvalidatePreview()
    {
        preview = null;
        confirm.IsEnabled = false;
    }

    /// <summary>按界面文化解析输入，禁止将组分隔符解释成十进制。</summary>
    private void Save()
    {
        var values = new Dictionary<string, decimal>();
        foreach (var pair in inputs)
        {
            if (!decimal.TryParse(pair.Value.Text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.CurrentCulture, out var value))
                throw new ProductionException(T("须填写有效数值", "A number is required"));
            values[pair.Key] = value;
        }
        edit = Session.Recipes.Save(SelectedId, name.Text, values, edit).Edit;
        publish.IsEnabled = true;
        InvalidatePreview();
        Inform(T("草稿已保存，可发布新版本。", "Draft saved. Ready to publish."));
    }

    /// <summary>发布后重新读取编辑号和版本，后续仍需明确预览。</summary>
    private void Publish()
    {
        var version = Session.Recipes.Publish(SelectedId, edit);
        edit = version.Edit + 1;
        VersionTable();
        publish.IsEnabled = false;
        Inform(T($"已发布 v{version.Version}，未写入设备。", $"Published v{version.Version}. No device write."));
    }

    /// <summary>恢复内容到草稿，仅下一次发布会增加版本。</summary>
    private void Restore()
    {
        Session.Recipes.Restore(SelectedId, Selected.Version, edit);
        Load(false);
        Inform(T("旧版已恢复到草稿。", "Version restored to draft."));
    }

    /// <summary>列出版本、作者及发布时间，列表选择与下拉框联动。</summary>
    private void VersionTable()
    {
        accept.Visibility = Visibility.Collapsed;
        InvalidatePreview();
        var items = Session.Recipes.Versions(SelectedId);
        versions.ItemsSource = items.Select(r => r with { Name = $"v{r.Version}   {r.Name}" }).ToList();
        versions.SelectedIndex = 0;
        table.SelectionChanged -= VersionSelected;
        Rows(table, T("版本|名称|字段值|发布人|时间", "Version|Name|Values|Author|Time"),
            items.Select(x => new[] { $"v{x.Version}", x.Name, string.Join(" / ", x.Values.Values),
                x.Author, x.Time.LocalDateTime.ToString("MM-dd HH:mm:ss") }));
        table.SelectionChanged += VersionSelected;
    }

    /// <summary>只更新选择，不隐式还原草稿或执行点位动作。</summary>
    private void VersionSelected(object sender, SelectionChangedEventArgs args)
    {
        if (table.SelectedIndex >= 0) versions.SelectedIndex = table.SelectedIndex;
    }

    /// <summary>预览明确区分原始值、工程目标和最终发送的编码。</summary>
    private void Preview()
    {
        accept.Visibility = Visibility.Collapsed;
        InvalidatePreview();
        table.SelectionChanged -= VersionSelected;
        var item = Session.Recipes.Preview(SelectedId, Selected.Version);
        Rows(table, T("目标点|字段|原始值|目标值|编码值", "Target|Field|Raw before|Target value|Encoded"),
            item.Changes.Select(x => new[] { x.Preview.Target, English ? x.Field.EnglishLabel ?? x.Field.Label : x.Field.Label,
                x.Preview.Original.ToString(), $"{x.Value} {x.Field.Unit}", x.Preview.Encoded.ToString() }));
        preview = item;
        confirm.IsEnabled = true;
        Inform($"{item.Recipe.Name}  v{item.Recipe.Version}  ·  {item.User}   " +
            T("正在预览已发布版本，核对后点确认下发。", "Review published values before applying."));
    }

    /// <summary>确认后立即移除票据，在途请求不能通过再次点击重放。</summary>
    private async Task Apply()
    {
        var item = preview ?? throw new ProductionException(T("请重新预览。", "Preview again."));
        InvalidatePreview();
        Inform(T("正在下发…", "Applying…"));
        try { Results(await Session.Recipes.ApplyAsync(item.Id)); }
        finally { _ = Dispatcher.InvokeAsync(() => confirm.IsEnabled = preview != null); }
    }

    /// <summary>仅查询在途或结果未知的子请求。</summary>
    private async Task Reconcile() => Results(await Session.Recipes.ReconcileAsync());

    /// <summary>原样展示分站回执，不以一次成功掩盖部分完成。</summary>
    private void Results(IReadOnlyList<TargetResult> items)
    {
        results = items;
        accept.Visibility = items.Any(x => x.Pending && x.Observation != null) ? Visibility.Visible : Visibility.Collapsed;
        InvalidatePreview();
        table.SelectionChanged -= VersionSelected;
        Rows(table, T("目标|编码值|当前值|状态|说明|时间", "Target|Encoded|Observed|Status|Detail|Time"),
            items.Select(x => new[] { x.Change.Preview.Target, x.Change.Preview.Encoded.ToString(),
                x.Observation?.Original.ToString() ?? "—", State(x.Result.Status), x.Result.Detail,
                x.Time.LocalDateTime.ToString("MM-dd HH:mm:ss") }));
        bool pending = items.Any(x => x.Pending);
        Inform(pending ? T("存在未决请求，请核对设备，禁止直接重发。", "Pending request. Reconcile without resending.") :
            $"{items.Count}   {T("条记录", "records")}", pending);
    }

    /// <summary>保持原请求历史未知，核实差异后允许工程师发起新的独立操作。</summary>
    private void AcceptDifference()
    {
        if (results.ElementAtOrDefault(table.SelectedIndex) is not { Pending: true, Observation: not null } row)
            throw new ProductionException(T("请选择有差异的未决请求。", "Select a pending discrepancy."));
        Session.Recipes.AcceptDifference(row.Key, row.Observation);
        Results(Session.Recipes.Results());
        Inform(T("已完成人工核对，原请求仍为未知。", "Difference reviewed. Previous write remains unknown."));
    }

    /// <summary>状态保持协议应答、回读和实际生效的区分。</summary>
    private string State(ApplyStatus status) => English ? status.ToString() : status switch
    {
        ApplyStatus.NotSent => "未发送", ApplyStatus.Sending => "待核对", ApplyStatus.Rejected => "已拒绝",
        ApplyStatus.Unknown => "结果未知", ApplyStatus.Acknowledged => "协议应答", ApplyStatus.Readback => "回读一致",
        ApplyStatus.Effective => "设备已生效", ApplyStatus.ReviewedDifference => "已核对差异", _ => "—"
    };
}
