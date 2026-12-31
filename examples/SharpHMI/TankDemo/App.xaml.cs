using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Production;
using Mugu.SharpHMI.Production.Wpf;
using Mugu.SharpHMI.Wpf;

namespace TankDemo;

/// <summary>将模拟硬件、生产存储与 WPF 类库组合在示例宿主内。</summary>
public partial class App : Application
{
    internal static App Instance => (App)Current;
    internal Simulation Plant { get; } = new();
    internal ProductionSession Session { get; private set; } = null!;
    internal string Folder { get; private set; } = "";
    internal bool Verify { get; private set; }
    private readonly TraceSource _log = new("TankDemo", SourceLevels.Warning);

    /// <summary>覆盖事件前准备动态端口，事件内的类库只看见通用站点。</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        Verify = e.Args.Contains("--verify");
        Folder = Path.Combine(AppContext.BaseDirectory, Verify ? "checks/" + Guid.NewGuid().ToString("N") : "data");
        Directory.CreateDirectory(Folder);
        _log.Listeners.Add(new TextWriterTraceListener(Path.Combine(Folder, "application.log")));
        var h = HmiResources.Current;
        h.Devices[0].Port = Plant.A.Port;
        h.Devices[1].Port = Plant.B.Port;
        var module = Resources.MergedDictionaries.OfType<ProductionResources>().Single();
        if (Verify) module.Store = new SqliteFactory { FileName = Path.Combine(Folder, "tanks.db") };
        module.Options = new() { ExportDirectory = Path.Combine(Folder, "reports"), OnError = Error };
        module.Initialized += InitializeDemo;
        h.Configure = s => s.AddSingleton<ILoggerProvider>(new DemoLog(_log));
        base.OnStartup(e);
    }

    /// <summary>只在本机从站示例中创建演示身份与测试数据。</summary>
    private void InitializeDemo(ProductionSession session)
    {
        Session = session;
        var first = session.NeedsAdministrator;
        if (first) session.InitializeAdministrator("admin", "123456");
        session.AddFault(new("E01", "液位超限", "核对进水与有效上限。", "High level", "Check inlet and current limit."));
        session.AddFault(new("E02", "通信中断", "核对站号、端口和连接。", "Link lost", "Check unit ID, port and link."));
        if (!session.Login("admin", "123456")) return;
        if (first)
        {
            session.SaveUser(new("operator", Role.Operator), "1234");
            session.SaveUser(new("viewer", Role.Viewer), "1111");
        }
        Seed("TankLimits", new() { ["BHigh"] = 80m });
        Seed("DualTank", new() { ["Speed"] = 65, ["BHigh"] = 85.5m });
    }

    /// <summary>只对空白定义生成演示数据，保留用户自己编辑的草稿。</summary>
    private void Seed(string id, Dictionary<string, decimal> values)
    {
        if (Session.Recipes.Draft(id) != null || Session.Recipes.Versions(id).Count > 0) return;
        var draft = Session.Recipes.Save(id, "标准批次", values, 0);
        Session.Recipes.Publish(id, draft.Edit);
    }

    /// <summary>异常带上下文写入正式诊断源。</summary>
    private void Error(Exception e)
    {
        _log.TraceEvent(TraceEventType.Error, 0, e.ToString());
        _log.Flush();
    }

    /// <summary>先停采集，再排空审计与样本，最后停止本机模拟器。</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        Plant.Dispose();
        _log.Close();
    }
}

/// <summary>将所有模块日志汇入示例目录，不写入用户的全局配置。</summary>
internal sealed class DemoLog(TraceSource source) : ILoggerProvider
{
    /// <summary>把来源类别纳入记录。</summary>
    public ILogger CreateLogger(string categoryName) => new Sink(categoryName, source);
    /// <summary>共享日志由应用退出时关闭。</summary>
    public void Dispose() => source.Flush();

    /// <summary>仅存储警告和错误，避免采集产生冗余日志。</summary>
    private sealed class Sink(string name, TraceSource source) : ILogger
    {
        /// <summary>当前示例不创建额外作用域。</summary>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        /// <summary>正常操作记录单独进入审计库。</summary>
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning;
        /// <summary>保留错误类型和关联设备。</summary>
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
        {
            if (!IsEnabled(level)) return;
            source.TraceEvent(TraceEventType.Warning, id.Id, $"{DateTimeOffset.Now:O} {name} {format(state, error)} {error?.Message}");
            source.Flush();
        }
    }
}
