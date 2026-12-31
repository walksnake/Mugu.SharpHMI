using System.Diagnostics;
using Opc.Ua;
using Opc.Ua.Client;

namespace Mugu.SharpHMI.OpcUa;

/// <summary>每次重建产生新的实现对象，避免在原会话中重放写操作。</summary>
internal interface IUaLink : IAsyncDisposable
{
    bool Healthy { get; }
    OpcUaSubscriptionInfo? Revised { get; }
    /// <summary>建立独立的安全会话并冻结本轮节点映射。</summary>
    Task StartAsync(CancellationToken token);
    /// <summary>按调用意图区分新读和通知。</summary>
    Task<UaRead> ReadAsync(ReadIntent intent, string? target, CancellationToken token);
    /// <summary>发送前复查元数据，返回拒绝原因或空值。</summary>
    Task<DriverWrite?> ValidateAsync(UaPoint point, CancellationToken token);
    /// <summary>单次发送，异常由上层归为未知。</summary>
    Task<DriverWrite> SendAsync(UaPoint point, object value, CancellationToken token);
}

/// <summary>SDK 返回站内结果，统一序号由上层分配。</summary>
internal sealed record UaRead(BatchKind Kind, DriverSample[] Values);

/// <summary>类型和权限变化需要新的会话代次，不能继续使用旧确认。</summary>
internal sealed class UaMappingChangedException() : IOException("OPC UA 节点映射、权限或类型发生变化");

/// <summary>会话内的 UA 服务调用，隔离 SDK 对象和公开契约。</summary>
internal sealed class UaLink(UaSettings settings, IOpcUaCredentials credentials, TimeProvider clock) : IUaLink
{
    private readonly ITelemetryContext _telemetry = DefaultTelemetry.Create(_ => { });
    private ISession _session = null!;
    private UaConnector? _connector;
    private UaReader _reader = null!;
    private UaBinding[] _bindings = [];
    private UaChanges? _changes;
    private volatile bool _failed;
    private bool _initialized;
    public bool Healthy => !_failed && _session is { Connected: true } && _changes?.Lost != true;
    public OpcUaSubscriptionInfo? Revised => _changes?.Info;

    /// <summary>先建立监控再获取初值。迟到的通知由新读水位隔离。</summary>
    public async Task StartAsync(CancellationToken token)
    {
        _connector = new UaConnector(settings, credentials, _telemetry);
        _session = await _connector.OpenAsync(token).ConfigureAwait(false);
        _session.KeepAliveInterval = Math.Clamp(settings.PublishMs * 3, 500, 5000);
        _session.KeepAlive += KeepAlive;
        await _session.FetchNamespaceTablesAsync(token).ConfigureAwait(false);
        _reader = new UaReader(_session, settings, clock);
        _bindings = await _reader.BindAsync(settings.Points, token).ConfigureAwait(false);
        if (!settings.Subscribe) return;
        _changes = new UaChanges(settings, clock, _telemetry);
        await _changes.StartAsync(_session, _bindings, token).ConfigureAwait(false);
    }

    /// <summary>会话级保活仅用于检测连接丢失，绝不更新点值。</summary>
    private void KeepAlive(ISession session, KeepAliveEventArgs args)
    {
        if (ServiceResult.IsBad(args.Status)) _failed = true;
    }

    /// <summary>核对读取必须绕开订阅缓存，增量缺口后必须恢复全量基线。</summary>
    public async Task<UaRead> ReadAsync(ReadIntent intent, string? target, CancellationToken token)
    {
        if (intent == ReadIntent.Verify)
        {
            var binding = _bindings.Single(b => b.Point.Id == target && b.CanRead && b.Point.Readable);
            var fresh = await _reader.ValuesAsync([binding], token).ConfigureAwait(false);
            _changes?.Observe(fresh, false);
            return new(BatchKind.Delta, fresh);
        }
        if (_changes is { BaselineNeeded: false } && intent != ReadIntent.Baseline)
        {
            var changed = await _changes.DrainAsync(_reader, _bindings, token).ConfigureAwait(false);
            return new(changed.Length == 0 ? BatchKind.KeepAlive : BatchKind.Delta, changed);
        }
        if (intent == ReadIntent.Baseline && _initialized)
            await ValidateMappingsAsync(_bindings, token).ConfigureAwait(false);
        var values = await _reader.ValuesAsync(_bindings, token).ConfigureAwait(false);
        _changes?.MarkRejected(values);
        _changes?.Observe(values, true);
        _initialized = true;
        return new(BatchKind.Full, values);
    }

    /// <summary>核对符号、索引、类型和用户操作权限。映射改变不能继续使用旧确认。</summary>
    private async Task ValidateMappingsAsync(UaBinding[] expected, CancellationToken token)
    {
        await _session.FetchNamespaceTablesAsync(token).ConfigureAwait(false);
        var current = await _reader.BindAsync(expected.Select(b => b.Point), token).ConfigureAwait(false);
        if (!expected.SequenceEqual(current)) throw new UaMappingChangedException();
    }

    /// <summary>用户权限以实际会话为准，不信任页面发来的可写标记。</summary>
    public async Task<DriverWrite?> ValidateAsync(UaPoint point, CancellationToken token)
    {
        var binding = _bindings.Single(b => b.Point == point);
        await ValidateMappingsAsync([binding], token).ConfigureAwait(false);
        if (binding.Error.Length != 0) return new(DriverWriteState.NotSent, binding.Error);
        return binding.CanWrite ? null : new(DriverWriteState.NotSent, "UA 节点或用户不允许写入");
    }

    /// <summary>只传入 Value 属性。不能在响应不明时切换服务重发。</summary>
    public async Task<DriverWrite> SendAsync(UaPoint point, object value, CancellationToken token)
    {
        _changes?.Fence(point.Id);
        var binding = _bindings.Single(b => b.Point == point);
        var request = new WriteValue
        {
            NodeId = binding.Node, AttributeId = Attributes.Value, Value = new DataValue(new Variant(value))
        };
        var response = await _session.WriteAsync(null, [request], token).ConfigureAwait(false);
        if (!StatusCode.IsGood(response.ResponseHeader.ServiceResult)) return UaValues.Result(response.ResponseHeader.ServiceResult);
        if (response.Results.Count != 1) throw new InvalidDataException("UA 写响应数量不匹配");
        return UaValues.Result(response.Results[0]);
    }

    /// <summary>给每个关闭步骤独立的短超时。失败后仍然释放客户端对象。</summary>
    public async ValueTask DisposeAsync()
    {
        if (_session == null) { _connector?.Dispose(); return; }
        _session.KeepAlive -= KeepAlive;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            if (_changes != null) await _changes.CloseAsync(_session, stop.Token).ConfigureAwait(false);
            await _session.CloseAsync(500, true, stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("UA 通道关闭异常 {0}", ex.GetType().Name);
        }
        finally { _session.Dispose(); _connector?.Dispose(); }
    }
}
