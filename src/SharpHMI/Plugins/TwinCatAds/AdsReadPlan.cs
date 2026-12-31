using static System.Buffers.Binary.BinaryPrimitives;

namespace Mugu.SharpHMI.TwinCatAds;

/// <summary>变量句柄和通知句柄作用域仅限于当前会话。</summary>
internal sealed record BoundField(AdsField Field, uint Handle = 0, uint Subscription = 0, string? Error = null);

/// <summary>设备要求重新取句柄时，旧凭据和通知整体过期。</summary>
internal sealed class ChangedLayoutException(string message) : IOException(message);

/// <summary>按最大子项数及请求、响应字节数分别限制 Sum Read。</summary>
internal sealed class AdsReadPlan(AdsOptions options, IAdsAccess access, TimeProvider clock)
{
    private bool _singleReads;

    /// <summary>错误点不会误占请求描述符或使其他点的值错位。</summary>
    public async Task<List<DriverSample>> ReadAsync(IEnumerable<BoundField> fields, string state,
        CancellationToken token)
    {
        var samples = new List<DriverSample>();
        var batch = new List<BoundField>();
        int bytes = 0;
        foreach (var item in fields)
        {
            if (item.Error != null)
            {
                samples.Add(new(item.Field.Id, null, PointQuality.Bad, item.Error, clock.GetTimestamp()));
                continue;
            }
            if (batch.Count >= options.BatchCount || (batch.Count + 1) * 12 > options.BatchBytes ||
                bytes + item.Field.Size + 4 > options.BatchBytes)
            {
                await SumAsync(batch, samples, state, token).ConfigureAwait(false);
                batch.Clear();
                bytes = 0;
            }
            batch.Add(item);
            bytes += item.Field.Size + 4;
        }
        if (batch.Count > 0) await SumAsync(batch, samples, state, token).ConfigureAwait(false);
        return samples;
    }

    /// <summary>单项核对永远显式读设备，不能复用通知和旧样本。</summary>
    public async Task<DriverSample> VerifyAsync(BoundField bound, string state, CancellationToken token)
    {
        if (bound.Error != null)
            return new(bound.Field.Id, null, PointQuality.Bad, bound.Error, clock.GetTimestamp());
        var data = new byte[bound.Field.Size];
        var reply = await access.ReadAsync(0xF005, bound.Handle, data, token).ConfigureAwait(false);
        if (!reply.DeviceError) reply.Require(data.Length);
        return Decode(bound.Field, data, reply, state, clock.GetTimestamp());
    }

    /// <summary>普通 F080 返回所有结果码，随后每个值保留原始大小，失败项也要推进偏移。</summary>
    private async Task SumAsync(List<BoundField> batch, List<DriverSample> samples, string state,
        CancellationToken token)
    {
        if (!_singleReads)
        {
            var data = new byte[batch.Sum(x => x.Field.Size + 4)];
            var reply = await access.ExchangeAsync(0xF080, (uint)batch.Count, data, Describe(batch), token)
                .ConfigureAwait(false);
            if (reply.Code != 0x701)
            {
                if (reply.InvalidHandle) throw new ChangedLayoutException(reply.Status);
                reply.Require(data.Length);
                DecodeBatch(batch, samples, state, data);
                return;
            }
            // 仅整组服务明确不支持时记住本会话的能力。禁止对超时、拒绝及单项失败重试。
            _singleReads = true;
        }
        foreach (var item in batch)
            samples.Add(await VerifyAsync(item, state, token).ConfigureAwait(false));
    }

    /// <summary>按句柄和目标宽度生成固定长度的 F080 描述符。</summary>
    private static byte[] Describe(List<BoundField> batch)
    {
        var request = new byte[12 * batch.Count];
        for (int i = 0; i < batch.Count; i++)
        {
            WriteUInt32LittleEndian(request.AsSpan(i * 12), 0xF005);
            WriteUInt32LittleEndian(request.AsSpan(i * 12 + 4), batch[i].Handle);
            WriteInt32LittleEndian(request.AsSpan(i * 12 + 8), batch[i].Field.Size);
        }
        return request;
    }

    /// <summary>先跳过状态表，按原始宽度定位每个返回值。</summary>
    private void DecodeBatch(List<BoundField> batch, List<DriverSample> samples, string state, byte[] data)
    {
        var stamp = clock.GetTimestamp();
        int cursor = batch.Count * 4;
        for (int i = 0; i < batch.Count; i++)
        {
            var f = batch[i].Field;
            var code = new AdsReply(ReadUInt32LittleEndian(data.AsSpan(i * 4)), f.Size);
            samples.Add(Decode(f, data.AsSpan(cursor, f.Size), code, state, stamp));
            cursor += f.Size;
        }
    }

    /// <summary>异常只污染对应子项，失效的符号版本必须触发全站重建。</summary>
    private static DriverSample Decode(AdsField field, ReadOnlySpan<byte> data, AdsReply reply, string state, long stamp)
    {
        if (reply.InvalidHandle) throw new ChangedLayoutException(reply.Status);
        if (reply.Code != 0) return new(field.Id, null, PointQuality.Bad, reply.Status, stamp);
        try { return new(field.Id, AdsValues.Decode(field, data), PointQuality.Good, $"{reply.Status} · {state}", stamp); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            return new(field.Id, null, PointQuality.Bad, ex.Message, stamp);
        }
    }
}
