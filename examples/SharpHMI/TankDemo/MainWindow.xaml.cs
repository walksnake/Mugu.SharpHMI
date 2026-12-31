using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Production.Wpf;
using Mugu.SharpHMI.Wpf;

namespace TankDemo;

/// <summary>验收台负责页面导航和仿真控制，通信与生产服务常驻应用。</summary>
public partial class MainWindow : Window
{
    private readonly HmiResources _host = HmiResources.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<int, FrameworkElement> _pages = [];
    private DateTimeOffset _messageUntil;
    internal bool English => _host.Language == "en-US";

    /// <summary>先绑定全局服务，页面按需创建并保留本地草稿。</summary>
    public MainWindow()
    {
        InitializeComponent();
        _host.ConfirmWrite = Confirm;
        _host.ReportError = Report;
        _host.Engine.Completed += Received;
        Menu.SelectedIndex = 0;
        _timer.Tick += Update;
        _timer.Start();
        Update(this, EventArgs.Empty);
        Closed += OnClosed;
        if (App.Instance.Verify) Loaded += Verify;
    }

    /// <summary>主窗口关闭不保留界面回调。</summary>
    private void OnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        _host.Engine.Completed -= Received;
        _host.ReportError = null;
        _host.ConfirmWrite = null;
    }

    /// <summary>进入页面只读缓存，离开不取消采集或尚未完成的写入。</summary>
    private void Navigate(object sender, SelectionChangedEventArgs e)
    {
        var index = Menu.SelectedIndex;
        if (index < 0 || PageHost == null) return;
        if (!_pages.TryGetValue(index, out var page)) _pages[index] = page = CreatePage(index);
        PageHost.Content = page;
        UpdateTitle();
    }

    /// <summary>同一身份和存储供所有生产面板复用。</summary>
    private FrameworkElement CreatePage(int index)
    {
        FrameworkElement page = index switch
        {
            0 => new Overview(), 1 => new Trends(), 2 => new RecipePanel(), 3 => new AlarmPanel(),
            4 => new ControlsPage(), 5 => new Gallery(), 6 => new RecordsPanel(),
            7 => new UserPanel(), _ => new Diagnostics()
        };
        if (page is ProductionPanel panel)
        {
            panel.Margin = new Thickness(6);
            panel.Session = App.Instance.Session;
            panel.English = English;
        }
        return page;
    }

    /// <summary>页标题沿用选中导航项的翻译。</summary>
    private void UpdateTitle()
    {
        var item = (StackPanel)Menu.SelectedItem;
        Heading.Text = ((TextBlock)item.Children[1]).Text;
    }

    /// <summary>运行时切换显示语言，保留输入草稿。</summary>
    private void ChangeLanguage(object sender, RoutedEventArgs e)
    {
        _host.Language = English ? "zh-CN" : "en-US";
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(_host.Language);
        Locale.Content = English ? "中文" : "EN";
        Banner.English = English;
        foreach (var panel in _pages.Values.OfType<ProductionPanel>()) panel.English = English;
        Dispatcher.InvokeAsync(UpdateTitle, DispatcherPriority.Background);
        _messageUntil = default;
        Update(sender, e);
    }

    /// <summary>级别、写入目标和候选值都可在触摸屏上核对。</summary>
    private bool Confirm(WriteTicket ticket)
    {
        var dialog = new ConfirmDialog(ticket, English) { Owner = this };
        return dialog.ShowDialog() == true;
    }

    /// <summary>点击告警栏直达事件列表。</summary>
    private void OpenAlarm(object sender, MouseButtonEventArgs e) => Menu.SelectedIndex = 3;

    /// <summary>界面状态只读取现有缓存和模拟器计数。</summary>
    private void Update(object? sender, EventArgs e)
    {
        var plant = App.Instance.Plant;
        var account = App.Instance.Session.CurrentUser;
        User.Text = $"{account.Name}   /   {account.Role}";
        Clock.Text = DateTime.Now.ToString("yyyy-MM-dd    HH:mm:ss");
        if (_messageUntil > DateTimeOffset.Now) return;
        var run = plant.Cycle ? English ? "Cycle" : "自动循环" : English ? "Hold" : "保持液位";
        Notice.Text = $"{run}     ·     A  127.0.0.1:{plant.A.Port}      B  127.0.0.1:{plant.B.Port}     ·     TX {plant.A.WriteCount + plant.B.WriteCount}";
    }

    /// <summary>命令回执可由后台线程发出。</summary>
    private void Received(WriteReceipt receipt) => Dispatcher.InvokeAsync(() =>
        Report($"{receipt.Target}   ·   {(English ? receipt.State : receipt.Detail)}"));

    /// <summary>错误信息短暂保留，不将异常吞掉。</summary>
    internal void Report(string text)
    {
        Notice.Text = text;
        _messageUntil = DateTimeOffset.Now.AddSeconds(9);
    }
}
