using Microsoft.Extensions.Logging;

namespace Mugu.SharpHMI;

/// <summary>每站独立采集和重连。串行化读取与写入，避免上一帧覆盖新写结果。</summary>
internal sealed class StationLoop(Device device, IPointDriver driver, ILogger logger, TimeProvider clock,
    Action<Device, DriverBatch?, long, string> publish) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _generation;
    private volatile bool _online;
    private long _epoch;
    private long _sequence;
    private long _baseline;
    private readonly int _refreshMs = device.Tags.Where(t => t.Access != "WriteOnly")
        .Select(t => t.MaxAgeMs / 2).DefaultIfEmpty(1500).Min();
    internal bool Online => _online && (driver is not IDetailedPointDriver d || d.Epoch == _epoch);
    internal Device Device => device;
    internal long Generation => _generation;

    /// <summary>由站点自己核实原生宽度与编码，页面不解释厂商类型。</summary>
    internal void ValidateCandidate(Tag tag, object value)
    {
        if (driver is IDetailedPointDriver detailed) detailed.ValidateCandidate(tag, value);
    }

    /// <summary>异常只影响本站，恢复后使用新的会话代次。</summary>
    internal async Task RunAsync(CancellationToken token)
    {
        int delay = device.PollIntervalMs;
        while (!token.IsCancellationRequested)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await PollAsync(token).ConfigureAwait(false);
                delay = device.PollIntervalMs;
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                Fail(e);
                delay = (int)Math.Clamp((long)delay * 2, 250, 5000);
            }
            finally { _gate.Release(); }
            await Task.Delay(delay, token).ConfigureAwait(false);
        }
    }

    /// <summary>代次切换时整体发布本站新快照。</summary>
    internal async Task PollAsync(CancellationToken token, string? verify = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (!driver.OwnsTimeout) timeout.CancelAfter(device.TimeoutMs);
        if (driver is IDetailedPointDriver detailed)
        {
            await AcquireAsync(detailed, verify, timeout.Token).ConfigureAwait(false);
            return;
        }
        var values = await driver.ReadAsync(timeout.Token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!_online) Interlocked.Increment(ref _generation);
        _online = true;
        var samples = values.Select(kv => new DriverSample(kv.Key, kv.Value)).ToArray();
        publish(device, new(Generation, ++_sequence, BatchKind.Full, samples), Generation, "");
    }

    /// <summary>只在同代递增批次上发布数据，断线恢复必须重新读取基线。</summary>
    private async Task AcquireAsync(IDetailedPointDriver d, string? verify, CancellationToken token)
    {
        bool refresh = !Online || clock.GetElapsedTime(_baseline).TotalMilliseconds >= _refreshMs;
        var intent = verify != null ? ReadIntent.Verify : refresh ? ReadIntent.Baseline : ReadIntent.Poll;
        var started = clock.GetTimestamp();
        var batch = await d.AcquireAsync(intent, verify, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (batch.Epoch != d.Epoch || batch.Epoch < _epoch) throw new IOException("会话已经失效");
        bool restart = !_online || batch.Epoch != _epoch;
        if (restart && verify != null) throw new IOException("回读期间会话变化");
        if ((restart || intent == ReadIntent.Baseline) && batch.Kind != BatchKind.Full)
            throw new IOException("缺少全量基线");
        if (!restart && batch.Sequence <= _sequence) throw new IOException("批次序号未递增");
        if (verify != null && (batch.Kind == BatchKind.KeepAlive ||
            !batch.Samples.Any(s => s.Id == verify && s.ObservedAt >= started)))
            throw new IOException("目标没有应答后的新读结果");
        if (restart) Interlocked.Increment(ref _generation);
        if (batch.Kind == BatchKind.Full) _baseline = clock.GetTimestamp();
        (_epoch, _sequence, _online) = (batch.Epoch, batch.Sequence, true);
        publish(device, batch, Generation, "");
    }

    /// <summary>记录故障并使数据立即失效，避免显示伪正常。</summary>
    internal void Fail(Exception e)
    {
        logger.LogWarning(e, "设备 {Device} 采集异常", device.Id);
        _online = false;
        publish(device, null, Generation, e.Message);
    }

    /// <summary>写操作等待本站当前采集结束，重复命令由协调层拒绝。</summary>
    internal async Task EnterAsync(CancellationToken token)
    {
        if (!await _gate.WaitAsync(device.TimeoutMs, token).ConfigureAwait(false))
            throw new TimeoutException("等待设备空闲超时");
    }
    /// <summary>无论成功与否都要放行后续采集。</summary>
    internal void Leave() => _gate.Release();

    /// <summary>只发一次，不能把发送中断当成明确拒绝。</summary>
    internal async Task<DriverWrite> SendAsync(Tag tag, object value, Guid requestId, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (!driver.OwnsTimeout) timeout.CancelAfter(device.TimeoutMs);
        if (driver is IDetailedPointDriver detailed)
            return await detailed.WriteOnceAsync(tag, value, _epoch, requestId, timeout.Token).ConfigureAwait(false);
        await driver.WriteAsync(tag, value, timeout.Token).ConfigureAwait(false);
        return new(DriverWriteState.Acknowledged);
    }

    /// <summary>等待当前请求退出后释放，阻止后台连接遗留。</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await driver.DisposeAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
}
