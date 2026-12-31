using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Mugu.SharpHMI.Production;
using Mugu.SharpHMI.Production.Wpf;
using static Fixtures;

/// <summary>隐藏测试宿主加载真实 WPF 模板并派发点击，不以此代替硬件触摸。</summary>
internal static class ViewTests
{
    /// <summary>分别实例化五种页面，再演练双站输入和语言切换。</summary>
    public static void Show_ProductionControls_TouchAndLanguage()
    {
        var plant = new Plant();
        using var session = Session(actions: plant.Actions);
        session.Recipes.Register(new("DualTank", 1, [
            new("Speed", "A 站泵速", "%", "A", 0, 100, 0, "Pump speed"),
            new("BHigh", "B 罐上限", "%", "ApplyHighLimit", 1, 100, 1, "Tank B limit")]));
        var window = new Window { Width = 940, Height = 590, Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            ProductionPanel[] panels = [new UserPanel(), new AlarmPanel(), new AlarmBanner(), new RecordsPanel()];
            foreach (var panel in panels) Show(window, panel, session);
            AlarmMessage_CustomResolver_ReusedByBothViews(window, session);
            Submit(window, session, plant);
            Register_AlarmSubset_ShowsInstalledAddress(session);
        }
        finally { window.Close(); }
    }

    /// <summary>告警地址与普通点一样核准，漏项只标记缺样。</summary>
    private static void Register_AlarmSubset_ShowsInstalledAddress(ProductionSession session)
    {
        var host = new Mugu.SharpHMI.Wpf.HmiResources();
        var module = new ProductionResources();
        var device = new Mugu.SharpHMI.Device { Id = "PLC_A", Driver = "Memory" };
        var alarm = new AlarmDefinition("TestAlarm", device.Id, "X20", "1", "过载", "Overload");
        module.State.Register(module, device, [alarm, alarm with { Id = "Other" }],
            new Dictionary<string, string> { [alarm.Id] = "X10" });
        module.State.Start(session, module.Alarms);
        var message = module.State.Message(session.Alarms.Open().First(x => x.Rule.Id == alarm.Id), false);
        if (device.Tags.Single().Address != "X10" || module.State.Missing != 2 || !message.Contains("X20 → X10"))
            throw new InvalidOperationException("诊断地址或未装载告警统计错误");
    }

    /// <summary>列表与顶栏解析同一事件，未知键保留原回退路径。</summary>
    private static void AlarmMessage_CustomResolver_ReusedByBothViews(Window window, ProductionSession session)
    {
        session.Alarms.Register(new("TestAlarm", "PLC_A", "A.Alert", "LocalMessage"));
        session.Update(new Dictionary<string, decimal?> { ["A.Alert"] = 1 },
            new Dictionary<string, bool> { ["PLC_A"] = true, ["PLC_B"] = true });
        var calls = new List<bool>();
        string? Resolve(AlarmEvent alarm, bool english)
        {
            if (alarm.Rule.Id != "TestAlarm") return null;
            calls.Add(english);
            return english ? "Alert" : "现场告警";
        }
        Show(window, new AlarmBanner { ResolveMessage = Resolve }, session);
        Check(calls.Contains(true) && calls.Contains(false));
        calls.Clear();
        Show(window, new AlarmPanel { ResolveMessage = Resolve }, session);
        Check(calls.Contains(true) && calls.Contains(false));
    }

    /// <summary>检查视图加载成功并且没有以错误提示代替布局。</summary>
    private static void Show(Window window, ProductionPanel panel, ProductionSession session)
    {
        panel.Session = session;
        window.Content = panel;
        Pump(window);
        Check(panel.Content is DockPanel or Border);
        panel.English = true;
        Pump(window);
        Check(panel.Content is DockPanel or Border);
    }

    /// <summary>从原生输入框保存新版本，再预览和下发，核对实际命令次数。</summary>
    private static void Submit(Window window, ProductionSession session, Plant plant)
    {
        var panel = new RecipePanel { Session = session };
        window.Content = panel;
        Pump(window);
        Find<ComboBox>(panel).First().SelectedIndex = 1;
        Pump(window);
        var fields = Find<TextBox>(panel).ToArray();
        Check(fields.Length == 3);
        fields[1].Text = "65";
        fields[2].Text = (85.5m).ToString();
        Click(panel, "保存草稿");
        Click(panel, "发布版本");
        Click(panel, "预览差异");
        Check(plant.Writes == 0);
        Click(panel, "确认下发");
        Pump(window);
        Check(plant.Writes == 2 && plant.Limit == 855);
        panel.English = true;
        Pump(window);
        Check(Find<TextBox>(panel).Last().Text == (85.5m).ToString());
    }

    /// <summary>仅在按钮确实启用时投递命令。</summary>
    private static void Click(DependencyObject element, string label)
    {
        var button = Find<Button>(element).Single(x => Equals(x.Content, label));
        Check(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    /// <summary>一次性处理已排队的模板和绑定任务。</summary>
    private static void Pump(Window window)
    {
        window.Dispatcher.Invoke(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
    }

    /// <summary>按实际视觉树寻找原生控件。</summary>
    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }
}
