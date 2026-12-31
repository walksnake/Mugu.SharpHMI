using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Markup;
using Microsoft.Extensions.DependencyInjection;
using System.Threading.Channels;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Production;
using Mugu.SharpHMI.Wpf;
using Point = Mugu.SharpHMI.Sample;

[assembly: InternalsVisibleTo("ProductionTests")]

namespace Mugu.SharpHMI.Production.Wpf;

/// <summary>把业务服务接到同一批采集事件和授权通道，不在页面内轮询。</summary>
public sealed class ProductionResources : ResourceDictionary, IActionPolicy, IDisposable
{
    private readonly Dictionary<(string Key, string Action), Role> _roles = [];
    private bool _restricted;
    public Dictionary<string, Role> ScopeRoles { get; } = [];
    public bool ReadOnly { get; set; }
    public long IdentityVersion => Session.IdentityVersion;
    public SessionState State { get; } = new();
    public static ProductionResources Current => Application.Current.Resources.MergedDictionaries
        .OfType<ProductionResources>().Single();
    private HmiResources _host = null!;
    private readonly Channel<Frame> _queue = Channel.CreateBounded<Frame>(256);
    private Task? _consumer;
    public ProductionSession Session { get; private set; } = null!;
    public IStoreFactory? Store { get; set; }
    public ProductionOptions Options { get; set; } = new();
    public IDeviceCommit? DeviceCommit { get; set; }
    public List<LimitAlarm> Alarms { get; } = [];
    public List<RecipeSchema> Recipes { get; } = [];
    public event Action<ProductionSession>? Initialized;
    public string Operator => Session.CurrentUser.Name;

    /// <summary>与应用级配置共同使用，设计器不打开存储或创建账户。</summary>
    public ProductionResources()
    {
        if (Application.Current == null || DesignerProperties.GetIsInDesignMode(new DependencyObject())) return;
        _host = HmiResources.Current;
        _host.RegisterModules += Register;
        _host.EngineReady += Attach;
        _host.EngineStopped += Dispose;
    }

    /// <summary>装配生产会话及声明式规则，不允许重复的授权源抢占写路径。</summary>
    private void Register(IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(IWritePolicy)))
            throw new ProductionException("生产服务不可与其他写入策略重复注册");
        if (Store == null) throw new ProductionException("缺少生产存储配置");
        _restricted = ScopeRoles.Count != 0;
        foreach (var action in _host.Actions)
        {
            if (!_restricted) break;
            if (action.Rule == null || !ScopeRoles.TryGetValue(action.Rule.Scope, out var role))
                throw new ProductionException($"未声明动作权限 {action.Id}");
            _roles.Add((action.Target, action.Id), role);
        }
        Session = new(Store.Open(), new(Preview, WriteAsync, DeviceCommit), Options);
        State.Start(Session, Alarms);
        foreach (var alarm in Alarms) Session.Alarms.Register(alarm.CreateRule(_host));
        foreach (var recipe in Recipes) Session.Recipes.Register(recipe.CreateDefinition(_host));
        Initialized?.Invoke(Session);
        services.AddSingleton<IWritePolicy>(this);
        _consumer = Task.Run(ConsumeAsync);
    }

    /// <summary>工作线程按顺序消费，不把存储访问放入采集锁。</summary>
    private void Attach(HmiEngine engine)
    {
        engine.Changed += Enqueue;
        _host.Refreshed += State.Refresh;
    }

    /// <summary>队列满时施加反压，避免丢弃告警边沿。</summary>
    private void Enqueue(IReadOnlyDictionary<string, Point> samples)
    {
        var links = _host.Devices.ToDictionary(d => d.Id, d => _host.Engine.IsOnline(d.Id));
        _queue.Writer.WriteAsync(new(samples, links)).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>非数值批号不进入数值历史。</summary>
    private async Task ConsumeAsync()
    {
        await foreach (var frame in _queue.Reader.ReadAllAsync())
        {
            try
            {
                UpdateSnapshot(Session, frame.Points, frame.Connected);
            }
            catch (Exception e)
            {
                if (Options.OnError != null) Options.OnError(e);
                else System.Diagnostics.Trace.TraceError("生产采样异常 {0}", e);
            }
        }
    }

    /// <summary>仅依据驱动的显式缺口标记归档，原始状态仅作证据。坏质量保留的旧值不能触发恢复。</summary>
    internal static void UpdateSnapshot(ProductionSession session, IReadOnlyDictionary<string, Point> points,
        IReadOnlyDictionary<string, bool> connected)
    {
        Dictionary<string, decimal?> values = [];
        Dictionary<string, string>? gaps = null;
        foreach (var (key, sample) in points)
        {
            if (sample.HasGap) (gaps ??= [])[key] = sample.NativeStatus;
            if (sample.Value is string) continue;
            values[key] = sample.ValidValue is { } value ? Convert.ToDecimal(value) : null;
        }
        session.Update(values, connected, gaps);
    }

    /// <summary>配方和手动写入共享限制与换算。</summary>
    private TargetPreview Preview(string action, decimal value) => Map(_host.Engine.Preview(action, value));

    /// <summary>保留实际点位原值、编码值和连接代次。</summary>
    private static TargetPreview Map(WriteTicket t) =>
        new(t.Target, Convert.ToDecimal(t.Original), Convert.ToDecimal(t.Value), t.Generation);

    /// <summary>重新验证预览后发送，不把通信成功冒充工艺确认。</summary>
    private async Task<ApplyResult> WriteAsync(string action, decimal value, TargetPreview expected, Guid id, CancellationToken token)
    {
        var ticket = _host.Engine.Preview(action, value, requestId: id);
        if (Map(ticket) != expected) return new(ApplyStatus.NotSent, "预览已变化");
        var result = await _host.Engine.SubmitAsync(ticket, true, token);
        return new(Enum.Parse<ApplyStatus>(result.State.ToString()), result.Detail);
    }

    /// <summary>身份由应用服务持有。</summary>
    public bool Authorize(string target, string action) => !ReadOnly && Session.CanWrite &&
        (!_restricted || _roles.TryGetValue((target, action), out var minimum) && Session.CurrentUser.Role >= minimum ||
            action == "Reconcile" && Session.CurrentUser.Role >= Role.Engineer && _roles.Keys.Any(x => x.Key == target));

    /// <summary>预览期间同名重登、账户禁用或角色下降都必须拒发。</summary>
    public void RecordIntent(Guid id, string target, string action, long identity)
    {
        if (!Authorize(target, action)) throw new UnauthorizedAccessException("当前动作未授权");
        Session.RecordIntent(id, target, _roles.GetValueOrDefault((target, action), Role.Operator), identity);
    }
    /// <summary>重启先恢复未决锁定，等待当前值确认。</summary>
    public bool RequiresReview(string target) => Session.RequiresReview(target);
    /// <summary>发送意图必须先落盘，失败则禁止操作。</summary>
    public void Record(Guid id, string target, string status)
    {
        if (status == "发送意图") Session.EnsureWrite();
        Session.CommandRecord(id, target, status);
    }

    /// <summary>停止时排空已经接收的采集，避免尾部记录丢失。</summary>
    public void Dispose()
    {
        if (_consumer == null) return;
        _host.Engine.Changed -= Enqueue;
        _host.Refreshed -= State.Refresh;
        _host.EngineStopped -= Dispose;
        _host.EngineReady -= Attach;
        _host.RegisterModules -= Register;
        _queue.Writer.Complete();
        _consumer.GetAwaiter().GetResult();
        Session.Dispose();
        _consumer = null;
    }

    /// <summary>连接状态和样本对应同一批次。</summary>
    private sealed record Frame(IReadOnlyDictionary<string, Point> Points, IReadOnlyDictionary<string, bool> Connected);
}

/// <summary>在生产控件模板中取得全局会话，无需在页面写后台代码。</summary>
public sealed class ProductionSessionExtension : MarkupExtension
{
    /// <summary>作用域由当前 Application 确定。</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) =>
        Application.Current?.Resources.MergedDictionaries.OfType<ProductionResources>().SingleOrDefault()?.Session;
}
