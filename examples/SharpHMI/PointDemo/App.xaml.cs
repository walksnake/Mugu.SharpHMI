using System.Windows;
using System.Windows.Controls;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Production;
using Mugu.SharpHMI.Production.Wpf;
using Mugu.SharpHMI.Wpf;

namespace PointDemo;

/// <summary>用单个内存站演示应用需要提供的配置和页面。</summary>
public partial class App : Application
{
    /// <summary>启动引擎前声明动作和权限，示例不使用外部设备。</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        bool check = e.Args.Contains("--verify");
        var host = HmiResources.Current;
        host.Catalog.Add([
            new("Line.Speed", "Speed", "UInt16", true, Actions: [new("Run", "Edit", "Line.Allow", Min: 1, Max: 90)]),
            new("Line.Allow", "Allow", "Bool", true, Actions: [new("Run", "Toggle")]),
            new("Line.Mode", "Mode", "UInt16", true, Actions: [new("Run", "Select", Choices: [1, 2])], Initial: "1"),
            new("Line.Jog", "Jog", "Bool", true, Actions: [new("Run", "Jog")])
        ]);
        host.Install(new Device { Id = "Line", Driver = "Memory", AllowWrites = true, PollIntervalMs = 60 });
        var module = ProductionResources.Current;
        module.ScopeRoles.Add("Run", Role.Operator);
        module.Store = new SqliteFactory { FileName = check ? $"checks/{Guid.NewGuid():N}.db" : "data/accounts.db" };
        module.Options = new() { PersistTelemetry = false };
        module.Alarms.Add(new() { Id = "SpeedHigh", Device = "Line", Point = "Line.Speed",
            MessageKey = "速度偏高", High = 75, RequireAck = false });
        base.OnStartup(e);
        MainWindow = (Window)LoadComponent(new Uri("Panel.xaml", UriKind.Relative));
        host.ReportError = message => ((TextBlock)MainWindow.FindName("Notice")).Text = message;
        if (check) { MainWindow.Left = -10000; MainWindow.ShowInTaskbar = false; }
        MainWindow.Show();
        if (check) Verify(host, module.Session);
    }

    /// <summary>独立验收使用临时账户，不使用运行目录中的正式身份。</summary>
    private async void Verify(HmiResources host, ProductionSession session)
    {
        try
        {
            var password = Guid.NewGuid().ToString("N");
            session.InitializeAdministrator("test", password);
            if (!session.Login("test", password)) throw new InvalidOperationException("验证登录失败");
            ((TabItem)MainWindow.FindName("Run")).IsSelected = true;
            MainWindow.UpdateLayout();
            var permit = (Button)MainWindow.FindName("Permit");
            var speed = (TextBox)MainWindow.FindName("Speed");
            await WaitAsync(() => permit.IsEnabled && !speed.IsEnabled);
            Press.GetCommand(permit)!.Execute(null);
            await WaitAsync(() => speed.IsEnabled);
            await CheckActions(host, session);
            Shutdown(0);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("验收失败 {0}", error);
            Shutdown(1);
        }
    }

    /// <summary>组反馈和点动必须经过内存驱动，告警来自生产采样。</summary>
    private async Task CheckActions(HmiResources host, ProductionSession session)
    {
        var engine = host.Engine;
        var group = (GroupButton)MainWindow.FindName("Modes");
        if (!group.Children.OfType<SelectableButton>().First().Selected)
            throw new InvalidOperationException("未按声明点型选中初始模式");
        group.Command!.Execute((ushort)2);
        await WaitAsync(() => Convert.ToInt32(group.SelectedValue) == 2);
        var jog = (Button)MainWindow.FindName("Jog");
        Press.GetCommand(jog)!.Execute(null);
        await WaitAsync(() => engine.Snapshot["Line.Jog"].ValidValue is true);
        Press.GetReleaseCommand(jog)!.Execute(null);
        await WaitAsync(() => !host.Jog.HasActive && engine.Snapshot["Line.Jog"].ValidValue is false);
        await engine.SubmitAsync(engine.Preview(engine.ActionId("Line.Speed", "Edit")!, 80), true);
        await WaitAsync(() => session.Alarms.Open().Count == 1);
    }

    /// <summary>给界面调度和后台回读留出有限时间。</summary>
    private static async Task WaitAsync(Func<bool> ready)
    {
        for (int i = 0; i < 40 && !ready(); i++) await Task.Delay(50);
        if (!ready()) throw new TimeoutException("示例未收到预期反馈");
    }
}
