using S7.Net.Protocol;

namespace Mugu.SharpHMI.S7;

/// <summary>只合并同一区域和 DB 的相邻字节，不跨越未授权空洞。</summary>
internal sealed class S7Driver(Device device, TsapPair pair, Dictionary<string,S7Point> points, TimeProvider clock)
    : IDetailedPointDriver
{
    private readonly S7Channel _channel = new(device, pair);
    private readonly SemaphoreSlim _gate = new(1,1);
    private readonly CancellationTokenSource _stop = new();
    private long _sequence;
    public long Epoch => _channel.Epoch;
    public string ChannelKey => $"S7:{device.Host.ToLowerInvariant()}:{device.Port}:{pair.Remote.SecondByte}";

    /// <summary>归一化为位范围，同时识别 DBW 和 DBX 的相互覆盖。</summary>
    public string TargetKey(Tag tag) => points[tag.Id].PhysicalKey;

    /// <summary>确认前确保位或数值可以无损传输。</summary>
    public void ValidateCandidate(Tag tag, object value) => points[tag.Id].Encode(value);

    /// <summary>核对期间不重新连接，避免把新设备的值当作同一次写的结果。</summary>
    public async Task<DriverBatch> AcquireAsync(ReadIntent intent, string? tagId, CancellationToken token)
    {
        using var deadline = Budget(token);
        await _gate.WaitAsync(deadline.Token).ConfigureAwait(false);
        try { return await ReadAsync(intent, tagId, deadline.Token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>限制单轮全部分包的总时长，直接调用插件时也有效。</summary>
    private CancellationTokenSource Budget(CancellationToken token)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, token);
        timeout.CancelAfter(device.TimeoutMs);
        return timeout;
    }

    /// <summary>核对目标需要独立当前读，不能沿用已关闭连接。</summary>
    private async Task<DriverBatch> ReadAsync(ReadIntent intent, string? tagId, CancellationToken token)
    {
        bool verify = intent == ReadIntent.Verify;
        if (verify && (tagId == null || !points.ContainsKey(tagId))) throw new ArgumentException("S7 核对目标无效");
        if (verify && !_channel.Connected) throw new IOException("S7 会话已经关闭");
        try
        {
            await _channel.ConnectAsync(token).ConfigureAwait(false);
            var result = new List<DriverSample>();
            foreach (var group in Plan(verify ? tagId : null))
                await ReadGroupAsync(group, result, token).ConfigureAwait(false);
            return new(Epoch, ++_sequence, verify ? BatchKind.Delta : BatchKind.Full, result);
        }
        catch
        {
            _channel.Dispose();
            throw;
        }
    }

    /// <summary>一项超出 PDU 只影响该项，不把半个字符串拼成成功样本。</summary>
    private async Task ReadGroupAsync(List<S7Point> group, List<DriverSample> result, CancellationToken token)
    {
        int start = group[0].Start;
        int length = group.Max(p => p.Start + p.Size) - start;
        if (length > _channel.Limit - 18)
        {
            result.Add(new(group[0].Tag.Id, null, PointQuality.Bad, "S7 单点超过协商的 PDU"));
            return;
        }
        var (code, data) = await _channel.ReadAsync(group[0], length, token).ConfigureAwait(false);
        var stamp = clock.GetTimestamp();
        foreach (var point in group)
            result.Add(code == 0xff ? point.Decode(data, point.Start - start, stamp) :
                new(point.Tag.Id, null, PointQuality.Bad, $"S7 0x{code:X2}", stamp));
    }

    /// <summary>请求为固定单项，回包需扣掉 ACK、参数及数据头 18 字节。</summary>
    private IEnumerable<List<S7Point>> Plan(string? only)
    {
        List<S7Point> current = [];
        int end = 0;
        foreach (var p in points.Values.Where(p => p.Tag.Access != "WriteOnly" && (only == null || p.Tag.Id == only))
            .OrderBy(p => p.Area).ThenBy(p => p.Db).ThenBy(p => p.Start))
        {
            if (current.Count != 0 && (current[0].Area != p.Area || current[0].Db != p.Db ||
                p.Start > end || Math.Max(end,p.Start+p.Size) - current[0].Start > _channel.Limit - 18))
            {
                yield return current;
                current = [];
                end = 0;
            }
            current.Add(p);
            end = Math.Max(end, p.Start + p.Size);
        }
        if (current.Count > 0) yield return current;
    }

    /// <summary>网络异常使本次结果未知，发送端不自行重新连接或补发。</summary>
    public async Task<DriverWrite> WriteOnceAsync(Tag tag, object value, long expectedEpoch, Guid requestId, CancellationToken token)
    {
        using var deadline = Budget(token);
        if (requestId == Guid.Empty) return new(DriverWriteState.NotSent, "缺失请求号");
        try { await _gate.WaitAsync(deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException ex) { return new(DriverWriteState.NotSent,ex.Message); }
        try { return await SendAsync(tag, value, expectedEpoch, deadline.Token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>排队后再次确认授权与会话，只允许一笔请求在途。</summary>
    private async Task<DriverWrite> SendAsync(Tag tag, object value, long expectedEpoch, CancellationToken token)
    {
        if (!device.AllowWrites || !points.TryGetValue(tag.Id,out var p) || p.Tag.Access == "ReadOnly" ||
            !_channel.Connected || expectedEpoch != Epoch || token.IsCancellationRequested)
            return new(DriverWriteState.NotSent, "S7 未授权、取消或连接已经变化");
        byte[] bytes;
        try { bytes = p.Encode(value); }
        catch (ArgumentException ex) { return new(DriverWriteState.NotSent,ex.Message); }
        try
        {
            var code = await _channel.WriteAsync(p,bytes,token).ConfigureAwait(false);
            return code == 0xff ? new(DriverWriteState.Acknowledged, NativeStatus: "0xFF") :
                new(DriverWriteState.Rejected, "S7 写请求被拒绝", $"0x{code:X2}");
        }
        catch (Exception ex)
        {
            _channel.Dispose();
            return new(DriverWriteState.Unknown, ex.Message);
        }
    }

    /// <summary>释放当前站连接。</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try { _channel.Dispose(); }
        finally { _gate.Release(); }
    }
}
