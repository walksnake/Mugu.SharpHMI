using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Mugu.SharpHMI.Wpf;

/// <summary>每个站独立筛选，卡片样式和展示文案由宿主指定。</summary>
public sealed class MonitorSection
{
    public string Station { get; set; } = "";
    public string Title { get; set; } = "";
    public Brush Background { get; set; } = Brushes.Transparent;
}

/// <summary>按点名复用卡片，周期刷新只更新变化的数值，不改变滚动位置或搜索条件。</summary>
public sealed class PointMonitor : ScrollViewer
{
    private readonly HmiResources _host = HmiResources.Current;
    public List<MonitorSection> Sections { get; } = [];
    public Brush CardBackground { get; set; } = Brushes.Beige;
    public string SearchLabel { get; set; } = "关键词";
    public string WriteLabel { get; set; } = "写入点位";
    private readonly Dictionary<string, TextBlock> _values = [];
    private readonly Dictionary<string, TextBlock> _writes = [];
    private readonly WrapPanel _receipts = new() { Background = Brushes.Gray };

    /// <summary>切换页签后释放刷新订阅，重新进入立即重读当前快照。</summary>
    public PointMonitor()
    {
        Loaded += (_, _) =>
        {
            if (Content == null) Build();
            _host.Refreshed += Refresh;
            Refresh(_host.Engine.Snapshot);
        };
        Unloaded += (_, _) => _host.Refreshed -= Refresh;
    }

    /// <summary>等待 XAML 完成站点和样式声明。</summary>
    private void Build()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        PanningMode = PanningMode.VerticalOnly;
        var body = new StackPanel();
        if (Sections.Count == 0)
            Sections.AddRange(_host.Devices.Select(d => new MonitorSection { Station = d.Id, Title = d.Id }));
        foreach (var section in Sections) AddStation(body, section.Station, section.Title, section.Background);
        body.Children.Add(new Label { Content = WriteLabel, Background = Brushes.AliceBlue, FontSize = 32 });
        body.Children.Add(_receipts);
        var refresh = new Button { Content = "刷新", Width = 160, Height = 80, Margin = new(0, 10, 0, 10) };
        refresh.Click += (_, _) => Refresh(_host.Engine.Snapshot);
        body.Children.Add(refresh);
        Content = body;
    }

    /// <summary>两个关键词分别绑定本分区，避免堆积机误用主机过滤条件。</summary>
    private void AddStation(StackPanel body, string id, string name, Brush color)
    {
        var query = new TextBox { Width = 400, Height = 50, FontSize = 24 };
        Keyboard.SetLayout(query, KeyboardLayout.Text);
        var title = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.AliceBlue, Height = 80 };
        title.Children.Add(new Label { Content = name, FontSize = 32, Width = 600, VerticalContentAlignment = VerticalAlignment.Center });
        title.Children.Add(new Label { Content = SearchLabel, Width = 250, HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center });
        title.Children.Add(query);
        body.Children.Add(title);
        var cards = new WrapPanel { Background = color };
        foreach (var point in Points(id))
            _values.Add(point.Key, AddCard(cards, point.Key, _host.AddressOf(point).ToString()));
        query.TextChanged += (_, _) => Filter(cards, query.Text.Trim());
        body.Children.Add(cards);
    }

    /// <summary>未导入点表的应用也能浏览原生设备声明。</summary>
    private IEnumerable<PointDefinition> Points(string station)
    {
        var known = _host.Catalog.Points.Values.Where(p => p.Key.StartsWith(station + ".", StringComparison.Ordinal)).ToArray();
        if (known.Length > 0) return known;
        return _host.Devices.Single(d => d.Id == station).Tags
            .Select(t => new PointDefinition(station + "." + t.Id, t.Address, t.Type));
    }

    /// <summary>点名和物理地址均可用于定位，未知值仍保留对应卡片。</summary>
    private static void Filter(Panel cards, string search)
    {
        foreach (Border card in cards.Children)
            card.Visibility = ((string)card.Tag).Contains(search, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>沿用旧机的斜线点名、米色背景和上下两行显示。</summary>
    private TextBlock AddCard(Panel cards, string key, string address)
    {
        var name = new TextBlock { Text = key.Replace('.', '/'), FontWeight = FontWeights.Bold };
        var value = new TextBlock();
        cards.Children.Add(new Border
        {
            Tag = name.Text + " " + address, ToolTip = address, Margin = new(10), Background = CardBackground,
            Padding = new(5), CornerRadius = new(5), Effect = new DropShadowEffect { BlurRadius = 5, Direction = 320, ShadowDepth = 5, Opacity = .5 },
            Child = new StackPanel { Children = { name, value }, MinWidth = 140 }
        });
        return value;
    }

    /// <summary>两站使用同一帧。待写值和最近回执分开标识。</summary>
    private void Refresh(IReadOnlyDictionary<string, Sample> snapshot)
    {
        foreach (var (key, label) in _values)
        {
            var sample = snapshot.GetValueOrDefault(key);
            var text = sample?.ValidValue?.ToString() ?? "—";
            if (label.Text != text) label.Text = text;
        }
        var pending = _host.Engine.PendingWrites;
        foreach (var key in _host.LastWrites.Keys.Union(pending.Keys))
        {
            if (!_writes.TryGetValue(key, out var value)) _writes[key] = value = AddCard(_receipts, key, key);
            string text = pending.TryGetValue(key, out var target) ? $"待写  {target}" : $"回执  {_host.LastWrites[key].Detail}";
            if (value.Text != text) value.Text = text;
        }
        foreach (var (key, value) in _writes)
            if (!pending.ContainsKey(key) && !_host.LastWrites.ContainsKey(key)) value.Text = "—";
    }
}
