using System.Diagnostics;
using Opc.Ua;

namespace Mugu.SharpHMI.OpcUa;

/// <summary>宿主可以注入凭据来源。构造驱动期间仅读取声明，不访问网络。</summary>
public sealed class OpcUaProvider(IOpcUaCredentials? credentials = null, TimeProvider? clock = null) : IDriverProvider
{
    public bool? UsesHostPort => false;

    /// <summary>只响应约定的配置入口。</summary>
    public bool Supports(string driver) => driver == "OpcUa";

    /// <summary>每个设备拥有单独的队列、密钥引用和会话。</summary>
    public IPointDriver Create(Device device)
    {
        if (!Supports(device.Driver)) throw new ArgumentException("非 OPC UA 设备");
        var settings = new UaSettings(device);
        return new OpcUaDriver(settings, () => new UaLink(settings,
            credentials ?? new DirectoryCredentials(), clock ?? TimeProvider.System));
    }
}

/// <summary>序列化会话生命周期，单次写入从校验到发送都必须在原代内完成。</summary>
public sealed class OpcUaDriver : IDetailedPointDriver
{
    private readonly Func<IUaLink> _factory;
    private readonly UaSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, UaPoint> _points;
    private IUaLink? _link;
    private long _epoch;
    private long _liveEpoch;
    private long _sequence;
    private bool _disposed;
    /// <summary>SDK 的异步断线信号也立即使尚未提交的旧票据失效。</summary>
    public long Epoch
    {
        get
        {
            var active = Interlocked.Read(ref _liveEpoch);
            if (active > 0 && _link?.Healthy == false)
                Interlocked.CompareExchange(ref _epoch, active + 1, active);
            return Interlocked.Read(ref _epoch);
        }
    }
    public string ChannelKey => _settings.Endpoint.AbsoluteUri;
    public OpcUaSubscriptionInfo? RevisedSubscription => _link?.Revised;

    /// <summary>保留不可变配置，不持有页面或自定义标签对象。</summary>
    internal OpcUaDriver(UaSettings settings, Func<IUaLink> factory)
    {
        _settings = settings;
        _factory = factory;
        _points = settings.Points.ToDictionary(p => p.Id);
    }

    /// <summary>物理地址按 URI 与原始标识关联，不受会话索引改变影响。</summary>
    public string TargetKey(Tag tag) => _points[tag.Id].Key;

    /// <summary>确认前检查原生 Byte、SByte 和 UTF-8 容量。</summary>
    public void ValidateCandidate(Tag tag, object value) => _points[tag.Id].Encode(value);

    /// <summary>连接和多批服务共用一个时间预算。只有采集任务可以建立新会话。</summary>
    public async Task<DriverBatch> AcquireAsync(ReadIntent intent, string? tagId, CancellationToken token)
    {
        using var timeout = Deadline(token);
        await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (intent == ReadIntent.Verify && _link?.Healthy != true)
                throw new IOException("OPC UA 核对期间会话已失效");
            if (_link?.Healthy != true)
            {
                await ConnectAsync(timeout.Token).ConfigureAwait(false);
                intent = ReadIntent.Baseline;
            }
            var result = await ReadCurrentAsync(intent, tagId, timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            if (_link?.Healthy != true) throw new IOException("OPC UA 采集会话已经断开");
            return new(Epoch, ++_sequence, result.Kind, result.Values);
        }
        catch (Exception ex)
        {
            await DisconnectAsync().ConfigureAwait(false);
            if (ex is OperationCanceledException or ObjectDisposedException) throw;
            throw new IOException("OPC UA 采集失败 " + Description(ex));
        }
        finally { _gate.Release(); }
    }

    /// <summary>映射更新后仅允许重建只读基线。核对请求不能跨代。</summary>
    private async Task<UaRead> ReadCurrentAsync(ReadIntent intent, string? tagId, CancellationToken token)
    {
        try { return await _link!.ReadAsync(intent, tagId, token).ConfigureAwait(false); }
        catch (UaMappingChangedException) when (intent != ReadIntent.Verify)
        {
            await ConnectAsync(token).ConfigureAwait(false);
            return await _link!.ReadAsync(ReadIntent.Baseline, null, token).ConfigureAwait(false);
        }
    }

    /// <summary>先锁定站，再检查权限、应用类型和本次连接代次。</summary>
    public async Task<DriverWrite> WriteOnceAsync(Tag tag, object value, long expectedEpoch, Guid requestId,
        CancellationToken token)
    {
        using var timeout = Deadline(token);
        try { await _gate.WaitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return new(DriverWriteState.NotSent, "UA 写入排队取消"); }
        try
        {
            if (_disposed || !_settings.AllowWrites || !_points.TryGetValue(tag.Id, out var point) || !point.Writable)
                return new(DriverWriteState.NotSent, "UA 目标不可写");
            if (_link?.Healthy != true || expectedEpoch != Epoch)
                return new(DriverWriteState.NotSent, "UA 会话已变化");
            object native;
            try { native = point.Encode(value); }
            catch (Exception ex) when (ex is OverflowException or ArgumentException or FormatException or InvalidCastException)
            {
                return new(DriverWriteState.NotSent, "UA 写值类型或范围错误");
            }
            return await CommitAsync(point, native, requestId, timeout.Token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>发送分界之后除明确拒绝外保守判未知，并断开旧会话。</summary>
    private async Task<DriverWrite> CommitAsync(UaPoint point, object native, Guid requestId, CancellationToken token)
    {
        bool dispatched = false;
        try
        {
            var problem = await _link!.ValidateAsync(point, token).ConfigureAwait(false);
            if (problem != null) return problem;
            token.ThrowIfCancellationRequested();
            if (!_link.Healthy) throw new IOException("UA 提交前会话失效");
            dispatched = true;
            return await _link.SendAsync(point, native, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var reason = Description(ex);
            Trace.TraceWarning("UA 请求 {0} 失败，进入发送阶段 {1}，原因 {2}", requestId, dispatched, reason);
            await DisconnectAsync().ConfigureAwait(false);
            return new(dispatched ? DriverWriteState.Unknown : DriverWriteState.NotSent, "UA 写入未完成", reason);
        }
    }

    /// <summary>服务返回码可诊断。第三方异常只暴露类型，避免带出凭据或目录信息。</summary>
    private static string Description(Exception error) => error is ServiceResultException service
        ? $"0x{service.StatusCode:X8} {StatusCodes.GetBrowseName(service.StatusCode)}" : error.GetType().Name;

    /// <summary>每次连接使用新的 SDK 实例，旧回调队列不会被继承。</summary>
    private async Task ConnectAsync(CancellationToken token)
    {
        await DisconnectAsync().ConfigureAwait(false);
        _link = _factory();
        await _link.StartAsync(token).ConfigureAwait(false);
        Interlocked.Exchange(ref _liveEpoch, Interlocked.Increment(ref _epoch));
        _sequence = 0;
    }

    /// <summary>先切换代次再异步释放，阻止迟到的票据通过核对。</summary>
    private async Task DisconnectAsync()
    {
        if (_link == null) return;
        Interlocked.Exchange(ref _liveEpoch, 0);
        Interlocked.Increment(ref _epoch);
        var previous = _link;
        _link = null;
        await previous.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>独立调用驱动时同样执行设备预算。</summary>
    private CancellationTokenSource Deadline(CancellationToken token)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_settings.Timeout);
        return deadline;
    }

    /// <summary>串行结束。重复释放不会重新连接服务器。</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            await DisconnectAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
