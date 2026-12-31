using System.IO;
using System.Windows;
using Mugu.SharpHMI.Production;
using Mugu.SharpHMI.Production.Wpf;
using Mugu.SharpHMI.Wpf;

namespace ProtocolDemo;

/// <summary>验收实例使用独立数据库，防止测试故障污染人工操作记录。</summary>
public partial class App : Application
{
    private readonly Plant _plant = new();

    /// <summary>证书和服务端准备完成后才触发 WPF 的全局资源初始化。</summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        Guid run=Guid.NewGuid();
        bool restart=e.Args.Length==2 && e.Args[0]=="--verify-restart" && Guid.TryParseExact(e.Args[1],"N",out run);
        bool verify = restart || e.Args.Contains("--verify");
        string folder = Path.Combine(AppContext.BaseDirectory, verify ? "checks/"+run.ToString("N") : "data");
        try
        {
            Directory.CreateDirectory(folder);
            var host = HmiResources.Current;
            var module = Resources.MergedDictionaries.OfType<ProductionResources>().Single();
            module.Store = new SqliteFactory { FileName=Path.Combine(folder,"verification.db") };
            module.Initialized += Initialize;
            await Task.Run(()=>_plant.StartAsync(host.Devices));
            base.OnStartup(e);
            var window = new MainWindow(host.Engine,module.Session,_plant);
            MainWindow=window;
            if (verify) await new Acceptance(host.Engine,module.Session,_plant).RunAsync(window,folder,restart);
            else { window.Closed+=(_,_)=>Shutdown(); window.Show(); return; }
            Shutdown();
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(folder,"error.log"),ex.ToString());
            if (!verify) MessageBox.Show(ex.Message,"多协议示例启动失败");
            Shutdown(1);
        }
    }

    /// <summary>身份与配方仅用于隔离演示站。</summary>
    private static void Initialize(ProductionSession session)
    {
        if(session.NeedsAdministrator) session.InitializeAdministrator("demo","123456");
        if(!session.Login("demo","123456")) throw new InvalidOperationException("模拟身份初始化失败");
        if(session.Recipes.Versions("Limits").Count>0) return;
        var draft=session.Recipes.Save("Limits","三站上限",
            new Dictionary<string,decimal> {["Siemens"]=86,["Omron"]=87,["Mc"]=88},0);
        session.Recipes.Publish("Limits",draft.Edit);
    }

    /// <summary>先关闭订阅和存储，再清理模拟站。</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        try { base.OnExit(e); }
        finally { Task.Run(async ()=>await _plant.DisposeAsync()).GetAwaiter().GetResult(); }
    }
}
