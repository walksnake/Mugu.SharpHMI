using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;

namespace Mugu.SharpHMI;

/// <summary>一个应用一套设备与点表，读者只获取不可变批次。</summary>
public sealed partial class HmiEngine : IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, StationLoop> _stations = [];
    private readonly Dictionary<string, Tag> _tags;
    private readonly Dictionary<string, Sample> _points;
    private readonly HmiSettings _settings;
    private readonly CalculationPlan _plan;
    private readonly TimeProvider _clock;
    private readonly ILogger _log;
    private Task[]? _tasks;
    private volatile bool _disposed;
    private volatile IReadOnlyDictionary<string, Sample> _snapshot;
    public IReadOnlyDictionary<string, Sample> Snapshot => _snapshot;
    public event Action<IReadOnlyDictionary<string, Sample>>? Changed;

    /// <summary>在后台任务启动前校验全部点表、计算与动作。</summary>
    public HmiEngine(HmiSettings settings, IEnumerable<IDriverProvider> drivers, IEnumerable<IPointFunction> functions,
        IEnumerable<IPointOperation> operations, TimeProvider clock, ILogger<HmiEngine> log, IWritePolicy? policy = null)
    {
        (_clock, _log) = (clock, log);
        var providers = drivers.ToArray();
        foreach (var device in settings.Devices)
            if (providers.SingleOrDefault(p => p.Supports(device.Driver))?.UsesHostPort is bool endpoint)
                device.ValidateNative(endpoint);
        _settings = settings = Freeze(settings);
        _tags = settings.Validate();
        _plan = new(settings, functions, _tags.Keys, log, clock);
        _points = _tags.Keys.Concat(settings.Calculations.Select(t => $"Calc.{t.Id}")).ToDictionary(k => k, _ => new Sample());
        _snapshot = Copy();
        _operations = operations.ToDictionary(o => o.Id);
        _actions = settings.Actions.ToDictionary(a => a.Id);
        _policy = policy ?? new LocalPolicy((id, key, s) => log.LogInformation("命令 {Id} {Key} {State}", id, key, s));
        ValidateActions();
        ValidateRules();
        foreach (var (key, tag) in _tags)
            if (tag.Access != "ReadOnly" && _policy.RequiresReview(key)) _unknown.Add(key);
        var targets = new WriteTargets();
        foreach (var device in settings.Devices)
        {
            var provider = providers.SingleOrDefault(p => p.Supports(device.Driver))
                ?? throw new ArgumentException($"缺少驱动 {device.Driver} ({device.Id})");
            var driver = provider.Create(device);
            _stations.Add(device.Id, new StationLoop(device, driver, log, clock, Publish));
            if (driver is IDetailedPointDriver detailed) targets.Check(device, detailed);
        }
    }

    /// <summary>切断与宿主可编辑配置的引用，避免确认期间被另一个窗口改写地址。</summary>
    private static HmiSettings Freeze(HmiSettings settings)
    {
        var options = new System.Text.Json.JsonSerializerOptions
        {
            PreferredObjectCreationHandling = System.Text.Json.Serialization.JsonObjectCreationHandling.Populate
        };
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(settings, options);
        return System.Text.Json.JsonSerializer.Deserialize<HmiSettings>(bytes, options)!;
    }

    /// <summary>重复打开窗口不会创建额外会话。</summary>
    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _tasks ??= _stations.Values.Select(s => Task.Run(() => s.RunAsync(_stop.Token)))
                .Append(Task.Run(ExpireAsync)).ToArray();
        }
    }

    /// <summary>视图与命令共用短名解析规则。</summary>
    public string Resolve(string key) => _settings.Resolve(key);
    /// <summary>点位质量仍需单独检查。</summary>
    public bool IsOnline(string id) => _stations.TryGetValue(id, out var station) && station.Online;

    /// <summary>按批次在锁内更新，再按发布顺序通知订阅方。</summary>
    private void Publish(Device device, DriverBatch? batch, long generation, string error)
    {
        lock (_sync)
        {
            if (_disposed) return;
            var now = _clock.GetTimestamp();
            var changed = new HashSet<string>();
            if (batch?.Kind == BatchKind.KeepAlive) return;
            var samples = batch?.Samples.ToDictionary(s => s.Id);
            foreach (var tag in device.Tags.Where(t => t.Access != "WriteOnly"))
            {
                var key = $"{device.Id}.{tag.Id}";
                var old = _points[key];
                var sample = samples?.GetValueOrDefault(tag.Id);
                if (sample == null && batch?.Kind == BatchKind.Delta) continue;
                if (old.Generation == generation && sample is {ObservedAt: > 0, Quality: PointQuality.Good}
                    && sample.ObservedAt < old.Newest) continue;
                _points[key] = Merge(old, sample, now, generation, error, tag.MaxAgeMs);
                changed.Add(key);
            }
            _plan.Refresh(_points, changed, now);
            Notify();
        }
    }

    /// <summary>坏点保留末值，计算、写入和告警依据质量判断是否可用。</summary>
    private Sample Merge(Sample old, DriverSample? sample, long now, long generation, string error, int maxAgeMs)
    {
        var observed = sample is {ObservedAt: > 0} ? sample.ObservedAt : now;
        var quality = sample?.Quality ?? PointQuality.Bad;
        if (quality == PointQuality.Good && sample?.Value == null) quality = PointQuality.Bad;
        if (observed > now || _clock.GetElapsedTime(observed, now).TotalMilliseconds > maxAgeMs)
        {
            quality = PointQuality.Bad;
            error = "样本过期或时间错误";
        }
        bool ok = quality == PointQuality.Good;
        var native = sample?.NativeStatus ?? "";
        var reason = ok ? "" : error != "" ? error : native != "" ? native :
            quality == PointQuality.Uncertain ? "样本质量可疑" : "缺少样本";
        var value = ok ? sample!.Value : old.Value;
        bool same = old.Generation == generation && old.Error == reason && old.Quality == quality &&
            old.HasGap == (sample?.HasGap == true) && Equals(old.Value, value);
        return new(value, reason, observed, observed, same ? old.Version : old.Version + 1,
            generation, ok ? _clock.GetUtcNow() : old.Time)
        {
            Quality = quality, NativeStatus = native, SourceUtc = sample?.SourceUtc, ServerUtc = sample?.ServerUtc,
            HasGap = sample?.HasGap == true
        };
    }

    /// <summary>显式时效扫描可用可控时钟验证停帧边界。</summary>
    public void CheckAge()
    {
        lock (_sync)
        {
            var now = _clock.GetTimestamp();
            var changed = new HashSet<string>();
            foreach (var (key, tag) in _tags)
            {
                var point = _points[key];
                if (!point.IsGood || _clock.GetElapsedTime(point.Oldest, now).TotalMilliseconds <= tag.MaxAgeMs) continue;
                _points[key] = point with { Error = "样本过期", Quality = PointQuality.Bad, Version = point.Version + 1 };
                changed.Add(key);
            }
            _plan.Refresh(_points, changed, now);
            if (changed.Count != 0) Notify();
        }
    }

    /// <summary>停帧不应无限期保留正常质量。</summary>
    private async Task ExpireAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50), _clock);
        while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false)) CheckAge();
    }

    /// <summary>复制一次，跨站的所有视图复用同一快照。</summary>
    private ReadOnlyDictionary<string, Sample> Copy() => new(new Dictionary<string, Sample>(_points));

    /// <summary>订阅方异常不能杀死采集线程，耗时工作由订阅方转入队列。</summary>
    private void Notify()
    {
        _snapshot = Copy();
        if (Changed is not { } handlers) return;
        foreach (Action<IReadOnlyDictionary<string, Sample>> handler in handlers.GetInvocationList())
        {
            try { handler(Snapshot); }
            catch (Exception ex) { _log.LogError(ex, "快照订阅异常"); }
        }
    }

    /// <summary>先停止调度，再释放驱动，不依赖 UI 消息循环。</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        await _stop.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(_tasks ?? []).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { _log.LogDebug("应用正在停止采集"); }
        finally
        {
            await Task.WhenAll(_stations.Values.Select(s => s.DisposeAsync().AsTask())).ConfigureAwait(false);
            _stop.Dispose();
        }
    }
}
