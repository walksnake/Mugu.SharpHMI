namespace Mugu.SharpHMI;

/// <summary>保留可疑质量，避免设备级在线掩盖单点故障。</summary>
public enum PointQuality { Good, Uncertain, Bad }
/// <summary>增量与保活不能给未采样的点续期。</summary>
public enum BatchKind { Full, Delta, KeepAlive }
/// <summary>核对写入必须绕过缓存。</summary>
public enum ReadIntent { Poll, Drain, Baseline, Verify }
/// <summary>设备时间与本机单调时间分离，便于跨站计算。</summary>
public sealed record DriverSample(string Id, object? Value, PointQuality Quality = PointQuality.Good,
    string NativeStatus = "", long ObservedAt = 0, DateTimeOffset? SourceUtc = null, DateTimeOffset? ServerUtc = null)
{
    public bool HasGap { get; init; }
}
/// <summary>序号只在驱动自己的一次会话内比较。</summary>
public sealed record DriverBatch(long Epoch, long Sequence, BatchKind Kind, IReadOnlyList<DriverSample> Samples);
/// <summary>只有协调器可以根据独立新读判定回读成功。</summary>
public enum DriverWriteState { NotSent, Rejected, Unknown, Acknowledged }
/// <summary>保留原始应答以便审计。</summary>
public sealed record DriverWrite(DriverWriteState State, string Detail = "", string NativeStatus = "");

/// <summary>绑定确认时的会话，禁止发送期间换站或自动重试。</summary>
public interface IWriteEvidenceDriver
{
    Task<DriverWrite> WriteOnceAsync(Tag tag, object value, long expectedEpoch, Guid requestId, CancellationToken token);
}

/// <summary>可选扩展，原有驱动继续按值字典接入。</summary>
public interface IDetailedPointDriver : IPointDriver, IWriteEvidenceDriver
{
    long Epoch { get; }
    string ChannelKey { get; }
    string TargetKey(Tag tag);
    /// <summary>静态编码预检不访问设备，提交前仍须复核动态权限和会话。</summary>
    void ValidateCandidate(Tag tag, object value) { }
    Task<DriverBatch> AcquireAsync(ReadIntent intent, string? tagId, CancellationToken token);

    /// <summary>旧客户端只交付有效点，避免坏点被读成零。</summary>
    async Task<IReadOnlyDictionary<string,object>> IPointDriver.ReadAsync(CancellationToken token)
    {
        var batch = await AcquireAsync(ReadIntent.Baseline, null, token).ConfigureAwait(false);
        return batch.Samples.Where(s => s.Quality == PointQuality.Good && s.Value != null)
            .ToDictionary(s => s.Id, s => s.Value!);
    }

    /// <summary>兼容旧会话的明确拒绝和发送后未知两种异常路径。</summary>
    async Task IPointDriver.WriteAsync(Tag tag, object value, CancellationToken token)
    {
        var result = await WriteOnceAsync(tag, value, Epoch, Guid.NewGuid(), token).ConfigureAwait(false);
        if (result.State == DriverWriteState.Acknowledged) return;
        if (result.State == DriverWriteState.Unknown) throw new IOException(result.Detail);
        throw new DriverRejectedException(result.Detail);
    }
}
