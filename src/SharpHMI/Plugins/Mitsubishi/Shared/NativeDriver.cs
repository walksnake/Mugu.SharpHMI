namespace Mugu.SharpHMI.Native;

/// <summary>将正常回应、明确拒绝和不确定状态分开，保留原始设备状态码。</summary>
internal sealed record NativeReply(byte[] Data, ushort Code = 0, bool Rejected = false)
{
    public string Status => $"0x{Code:X4}";
}

/// <summary>每条通道只负责收发，不承担重试、业务授权或缓存。</summary>
internal interface INativeWire : IDisposable
{
    /// <summary>打开实际传输，只有读取路径能建立连接。</summary>
    Task OpenAsync(CancellationToken token);
    /// <summary>对一个连续块进行一次读或写。</summary>
    Task<NativeReply> ExchangeAsync(Block block, byte[]? write, CancellationToken token);
    /// <summary>丢弃旧会话。</summary>
    void Close();
}

/// <summary>轮询和主动核对通过同一站锁，正常回执之后必须重新读取目标。</summary>
internal sealed class NativeDriver(Device device, string channelKey, NativePlan plan, INativeWire wire, TimeProvider clock,
    IWordBitWriter? bitWriter = null) : IDetailedPointDriver, IReservedWriteTargets
{
    public IEnumerable<string> ReservedTargets => bitWriter == null ? [] : [bitWriter.ReservedTarget];
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly int _timeout = device.TimeoutMs;
    private readonly bool _enabled = device.AllowWrites;
    private long _epoch, _sequence;
    private bool _connected;
    private int _closed;
    public long Epoch => Interlocked.Read(ref _epoch);
    public string ChannelKey => channelKey;

    /// <summary>同一物理空间按位比较，跨类型别名无法冒充独立写入区。</summary>
    public string TargetKey(Tag tag) => plan[tag.Id].Target;

    /// <summary>确认前检查目标区与多字编码约束。</summary>
    public void ValidateCandidate(Tag tag, object value) => plan[tag.Id].Encode(tag, value);

    /// <summary>完整读批次应用一个总时限，核对时强制发起新的单点读。</summary>
    public async Task<DriverBatch> AcquireAsync(ReadIntent intent, string? tagId, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_closed != 0, this);
        bool verify = intent == ReadIntent.Verify;
        var blocks = verify ? ForVerify(tagId) : plan.Reads;
        using var limit = Budget(token);
        await _mutex.WaitAsync(limit.Token).ConfigureAwait(false);
        try
        {
            if (!_connected && verify) throw new IOException("未建立会话，不能核对旧请求。");
            if (!_connected) await OpenAsync(limit.Token).ConfigureAwait(false);
            List<DriverSample> result = [];
            foreach (var block in blocks)
            {
                var reply = await wire.ExchangeAsync(block, null, limit.Token).ConfigureAwait(false);
                long at = clock.GetTimestamp();
                foreach (var point in block.Points) result.Add(point.Decode(block, reply, at));
            }
            return new(Epoch, ++_sequence, verify ? BatchKind.Delta : BatchKind.Full, result);
        }
        catch
        {
            Disconnect();
            throw;
        }
        finally { _mutex.Release(); }
    }

    /// <summary>超时覆盖排队、连接和本轮全部分块，直接调用也受约束。</summary>
    private CancellationTokenSource Budget(CancellationToken token)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, token);
        limit.CancelAfter(_timeout);
        return limit;
    }

    /// <summary>不能对只写点伪造回读。</summary>
    private IReadOnlyList<Block> ForVerify(string? tagId)
    {
        var point = plan[tagId ?? throw new ArgumentException("主动核对缺少目标。")];
        if (!point.Readable) throw new ArgumentException($"点 {tagId} 不可读。");
        return [Block.Single(point)];
    }

    /// <summary>每次重建时使之前的所有预览失效。</summary>
    private async Task OpenAsync(CancellationToken token)
    {
        await wire.OpenAsync(token).ConfigureAwait(false);
        Interlocked.Increment(ref _epoch);
        _sequence = 0;
        _connected = true;
    }

    /// <summary>发送前的失败和已发后的不确定结果不可混同。</summary>
    public async Task<DriverWrite> WriteOnceAsync(Tag tag, object value, long expectedEpoch, Guid requestId, CancellationToken token)
    {
        if (!_enabled || _closed != 0 || requestId == Guid.Empty) return new(DriverWriteState.NotSent, "设备未启用写入或请求号无效。");
        try
        {
            var point = plan[tag.Id];
            var payload = point.Encode(tag, value);
            using var limit = Budget(token);
            await _mutex.WaitAsync(limit.Token).ConfigureAwait(false);
            try
            {
                if (!_connected || Epoch != expectedEpoch || limit.IsCancellationRequested)
                    return new(DriverWriteState.NotSent, "会话已变化或请求已取消。");
                return await SendAsync(point, payload, requestId, limit.Token).ConfigureAwait(false);
            }
            finally { _mutex.Release(); }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or
                                   OperationCanceledException or ObjectDisposedException or DriverRejectedException)
        {
            return new(DriverWriteState.NotSent, ex.Message);
        }
    }

    /// <summary>设备明确否定原因以外的异常一律保守处理，禁止自动补写。</summary>
    private async Task<DriverWrite> SendAsync(NativePoint point, byte[] payload, Guid id, CancellationToken token)
    {
        try
        {
            if (point.Address.Mask.HasValue)
            {
                if (bitWriter == null) return new(DriverWriteState.NotSent, "未启用字内位写入。");
                return await bitWriter.WriteAsync(wire, point.Address, payload[0] != 0, id, token).ConfigureAwait(false);
            }
            var reply = await wire.ExchangeAsync(Block.Single(point), payload, token).ConfigureAwait(false);
            if (reply.Code == 0) return new(DriverWriteState.Acknowledged, "协议已应答", reply.Status);
            return new(reply.Rejected ? DriverWriteState.Rejected : DriverWriteState.Unknown,
                $"设备返回 {reply.Status}", reply.Status);
        }
        catch (DriverRejectedException) { throw; }
        catch (PreparationException ex)
        {
            Disconnect();
            return new(DriverWriteState.NotSent, ex.Message);
        }
        catch (Exception ex)
        {
            Disconnect();
            return new(DriverWriteState.Unknown, $"结果未知，需独立核对。{ex.Message}");
        }
    }

    /// <summary>连接中断时提前使未决确认失效。</summary>
    private void Disconnect()
    {
        if (_connected) Interlocked.Increment(ref _epoch);
        _connected = false;
        wire.Close();
    }

    /// <summary>释放前等待当前操作完成，避免后台接收继续更新已卸载的设备。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _mutex.WaitAsync().ConfigureAwait(false);
        try { Disconnect(); wire.Dispose(); }
        finally { _mutex.Release(); _stop.Dispose(); }
    }
}
