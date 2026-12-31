using Microsoft.Extensions.Logging;

namespace Mugu.SharpHMI.TwinCatAds;

/// <summary>串行化每个站的连接、采集与一次性写入。仅只读操作能在符号变化后重新取基线。</summary>
internal sealed class AdsDriver(AdsOptions options, TimeProvider clock, ILoggerFactory logging) : IDetailedPointDriver
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger _logger = logging.CreateLogger<AdsDriver>();
    private AdsSession? _session;
    private long _epoch;
    private long _sequence;
    private bool _disposed;
    public long Epoch => Interlocked.Read(ref _epoch);
    public string ChannelKey => options.Channel;

    /// <summary>相同符号大小写别名映射为同一物理写目标。</summary>
    public string TargetKey(Tag tag) => options.Fields[tag.Id].Path.ToUpperInvariant();

    /// <summary>在任何发送意图之前检查 STRING 与 WSTRING 容量。</summary>
    public void ValidateCandidate(Tag tag, object value) => AdsValues.Encode(options.Fields[tag.Id], value);

    /// <summary>首次连接或版本变化后全量校验，禁止把旧代的应答用于当前核对。</summary>
    public async Task<DriverBatch> AcquireAsync(ReadIntent intent, string? tagId, CancellationToken token)
    {
        using var timeout = Deadline(token);
        await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return await QueryAsync(intent, tagId, timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            await InvalidateAsync().ConfigureAwait(false);
            throw;
        }
        finally { _gate.Release(); }
    }

    /// <summary>符号过期时只额外取一次快照，所有分批和重建共享原始预算。</summary>
    private async Task<DriverBatch> QueryAsync(ReadIntent intent, string? id, CancellationToken token)
    {
        try { return await ReadAsync(intent, id, token).ConfigureAwait(false); }
        catch (ChangedLayoutException error) when (intent != ReadIntent.Verify)
        {
            _logger.LogWarning(error, "重新解析 ADS 符号 {Channel}", ChannelKey);
            await InvalidateAsync().ConfigureAwait(false);
            return await ReadAsync(ReadIntent.Baseline, null, token).ConfigureAwait(false);
        }
    }

    /// <summary>新会话从独立序号起步，成功建立后才接受命令。</summary>
    private async Task<DriverBatch> ReadAsync(ReadIntent intent, string? id, CancellationToken token)
    {
        if (_session == null)
        {
            if (intent == ReadIntent.Verify) throw new IOException("ADS 原始会话已退出，不能作写后核对。");
            _session = new(options, new AdsAccess(options, logging), clock, _logger);
            Interlocked.Increment(ref _epoch);
            _sequence = 0;
            await _session.OpenAsync(token).ConfigureAwait(false);
        }
        var result = await _session.ReadAsync(intent, id, token).ConfigureAwait(false);
        return new(Epoch, ++_sequence, result.Kind, result.Samples);
    }

    /// <summary>未发送、明确拒绝和已发未知在采集层分开处理。</summary>
    public async Task<DriverWrite> WriteOnceAsync(Tag tag, object value, long expectedEpoch, Guid requestId,
        CancellationToken token)
    {
        using var timeout = Deadline(token);
        try { await _gate.WaitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException e) { return new(DriverWriteState.NotSent, e.Message); }
        try
        {
            if (_disposed || _session == null || expectedEpoch != Epoch)
                return new(DriverWriteState.NotSent, "ADS 预览会话已过期。");
            if (!options.Writable || !options.Fields.TryGetValue(tag.Id, out var field) ||
                !field.Writable || field.Path != tag.Address || field.Type != tag.Type)
                return new(DriverWriteState.NotSent, "ADS 目标只读或映射已改变。");
            return await WriteAsync(_session, field, value, requestId, timeout.Token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>同一请求只调用一次 SDK 写服务。调用后拿不到可靠回执时禁止重发。</summary>
    private async Task<DriverWrite> WriteAsync(AdsSession session, AdsField field, object value,
        Guid id, CancellationToken token)
    {
        bool entered = false;
        try
        {
            var data = AdsValues.Encode(field, value);
            var handle = await session.PrepareAsync(field.Id, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            entered = true;
            var reply = await session.SendAsync(handle, data, token).ConfigureAwait(false);
            if (reply.Code == 0) return new(DriverWriteState.Acknowledged, "ADS 已应答。", reply.Status);
            if (reply.InvalidHandle || !reply.Refused) await InvalidateAsync().ConfigureAwait(false);
            return new(reply.Refused ? DriverWriteState.Rejected : DriverWriteState.Unknown, reply.Status, reply.Status);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "ADS 请求 {Id} 进入发送阶段 {Entered}", id, entered);
            if (entered || e is not (DriverRejectedException or ArgumentException or OverflowException))
                await InvalidateAsync().ConfigureAwait(false);
            return new(entered ? DriverWriteState.Unknown : DriverWriteState.NotSent, e.Message);
        }
    }

    /// <summary>直接调用驱动和经站点调度调用使用相同的整体超时限制。</summary>
    private CancellationTokenSource Deadline(CancellationToken token)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(options.Timeout);
        return timeout;
    }

    /// <summary>释放前先推进代次，外部读取到的旧凭据立即失效。</summary>
    private async ValueTask InvalidateAsync()
    {
        if (_session == null) return;
        var old = _session;
        _session = null;
        Interlocked.Increment(ref _epoch);
        await old.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>关闭期间禁止重新连接。</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            await InvalidateAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
