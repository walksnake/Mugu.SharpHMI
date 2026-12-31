using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;
using Microsoft.Extensions.DependencyInjection;

[assembly: XmlnsDefinition("urn:mugu:sharphmi", "Mugu.SharpHMI.Wpf")]
[assembly: XmlnsDefinition("urn:mugu:sharphmi", "Mugu.SharpHMI.Wpf.Declarations")]

namespace Mugu.SharpHMI.Wpf;

/// <summary>由 Application 的合并资源字典管理整个进程内的 HMI 生命周期。</summary>
public sealed class HmiResources : ResourceDictionary
{
    private static readonly ConditionalWeakTable<Application, HmiResources> Active = new();
    private readonly HmiSettings _settings = new();
    private Composition? _services;
    private IDisposable? _keyboard;
    private HmiEngine? _engine;
    internal ViewRegistry Views { get; } = new();
    public JogCoordinator Jog { get; } = new();
    public PointCatalog Catalog { get; } = new();

    /// <summary>控件提示和监控卡片共用同一个分站查询入口。</summary>
    public PointAddress AddressOf(PointDefinition point)
    {
        var station = point.Key.Split('.')[0];
        var device = Devices.SingleOrDefault(d => d.Id == station);
        return device == null ? new(point.Address, null) : PointCatalog.Resolve(device, point);
    }
    public IReadOnlyDictionary<string, WriteReceipt> LastWrites => Views.Results;
    public event Action<IReadOnlyDictionary<string, Sample>> Refreshed
    {
        add => Views.Refreshed += value;
        remove => Views.Refreshed -= value;
    }

    /// <summary>装配已选择的设备，调用方仍可在启动前追加其他声明。</summary>
    public void Install(Device device, IReadOnlyDictionary<string, string>? verified = null)
    {
        Catalog.Install(device, Actions, verified);
        Devices.Add(device);
    }

    /// <summary>非阻塞错误出口供全屏宿主接入本地提示条。</summary>
    internal void Report(string message)
    {
        if (ReportError != null) ReportError(message);
        else System.Diagnostics.Trace.TraceError("操作失败 {0}", message);
    }
    public HmiEngine Engine => _engine ?? throw new InvalidOperationException("应用尚未启动");
    public static HmiResources Current => Active.TryGetValue(Application.Current, out var hmi) ? hmi :
        throw new InvalidOperationException("请在 App.xaml 的合并字典注册 HmiResources");
    public List<Device> Devices => _settings.Devices;
    public List<ComputedTag> Calculations => _settings.Calculations;
    public List<PointAction> Actions => _settings.Actions;
    public string DefaultDevice { get => _settings.DefaultDevice; set => _settings.DefaultDevice = value; }
    public TouchInput TouchInput { get; set; } = new();
    public Translations? Words { get; set; }
    public string Language
    {
        get => Views.Culture.Name;
        set
        {
            if (Language == value) return;
            Views.ChangeCulture(value);
            LanguageChanged?.Invoke();
        }
    }
    public bool English => Views.Culture.TwoLetterISOLanguageName == "en";
    public event Action? LanguageChanged;

    /// <summary>只替换语言层，保留当前页面和其输入、滚动上下文。</summary>
    public void SwitchLanguage(string culture, ResourceDictionary? overlay)
    {
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        if (_overlay != null) dictionaries.Remove(_overlay);
        if (overlay != null) dictionaries.Add(overlay);
        _overlay = overlay;
        Language = culture;
    }
    private ResourceDictionary? _overlay;
    public Action<IServiceCollection>? Configure { get; set; }
    public event Action<IServiceCollection>? RegisterModules;
    public event Action<HmiEngine>? EngineReady;
    public event Action? EngineStopped;
    public Func<WriteTicket, bool>? ConfirmWrite { get; set; }
    public Action<string>? ReportError { get; set; }

    /// <summary>设计器只解析资源，不执行驱动发现或采集。</summary>
    public HmiResources()
    {
        if (Application.Current is not { } app || DesignerProperties.GetIsInDesignMode(new DependencyObject())) return;
        if (!Active.TryAdd(app, this)) throw new InvalidOperationException("每个应用只能声明一份 HmiResources");
        app.Startup += Start;
        app.Exit += Stop;
    }

    /// <summary>配置完成后才解析插件，首个窗口出现前即可采集。</summary>
    private void Start(object sender, StartupEventArgs e)
    {
        var app = (Application)sender;
        if (!app.Resources.MergedDictionaries.Contains(this))
            throw new InvalidOperationException("HmiResources 须放在应用合并字典");
        using var stream = typeof(HmiResources).Assembly.GetManifestResourceStream("SharpHMI.Plugins")!;
        _services = new Composition(JsonSerializer.Deserialize<string[]>(stream)!, services =>
        {
            Composition.Discover(services, Path.Combine(AppContext.BaseDirectory, "HmiPlugins"));
            Configure?.Invoke(services);
            RegisterModules?.Invoke(services);
        });
        _engine = _services.Create(_settings);
        Words ??= app.TryFindResource("Words") as Translations;
        Views.Start(_engine, Words, app.Dispatcher);
        _keyboard = TouchInput.Attach();
        EngineReady?.Invoke(_engine);
        _engine.Start();
    }

    /// <summary>先解除界面回调，驱动停止无需调度回 UI 线程。</summary>
    private void Stop(object sender, ExitEventArgs e)
    {
        var app = (Application)sender;
        app.Startup -= Start;
        app.Exit -= Stop;
        Views.Stop();
        _keyboard?.Dispose();
        _engine?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        EngineStopped?.Invoke();
        _services?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Active.Remove(app);
    }
}
