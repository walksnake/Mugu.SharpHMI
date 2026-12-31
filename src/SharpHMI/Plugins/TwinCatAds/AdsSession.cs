using Microsoft.Extensions.Logging;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Mugu.SharpHMI.TwinCatAds;

/// <summary>符号版本、值句柄、通知队列和通知句柄共用一次会话生命周期。</summary>
internal sealed class AdsSession(AdsOptions options, IAdsAccess access, TimeProvider clock, ILogger logger)
    : IAsyncDisposable
{
    private readonly Dictionary<string, BoundField> _bindings = [];
    private readonly AdsReadPlan _plan = new(options, access, clock);
    private readonly AdsInbox _inbox = new(options.QueueCapacity);
    private byte _version;
    private bool _refresh = true;
    private string _state = "";

    /// <summary>先取版本，再逐项检查并创建句柄。末尾再检查一次，阻断跨下载批次。</summary>
    public async Task OpenAsync(CancellationToken token)
    {
        access.Changed += _inbox.Offer;
        await access.ConnectAsync(token).ConfigureAwait(false);
        _state = await access.StateAsync(token).ConfigureAwait(false);
        _version = await VersionAsync(token).ConfigureAwait(false);
        var info = new byte[16384];
        foreach (var field in options.Fields.Values)
        {
            var bound = await ResolveAsync(field, info, token).ConfigureAwait(false);
            _bindings.Add(field.Id, bound);
            if (!options.Subscribe || !field.Readable || bound.Error != null) continue;
            var (subscription, result) = await access.SubscribeAsync(field, bound.Handle, token).ConfigureAwait(false);
            if (!result.DeviceError) result.Require();
            _bindings[field.Id] = result.Code == 0
                ? bound with { Subscription = subscription }
                : bound with { Error = result.Status };
        }
        await CheckVersionAsync(token).ConfigureAwait(false);
    }

    /// <summary>任何点型不匹配都只让该点失效，禁止直接盲写。</summary>
    private async Task<BoundField> ResolveAsync(AdsField field, byte[] info, CancellationToken token)
    {
        var name = field.Name;
        var result = await access.ExchangeAsync(0xF009, 0, info, name, token).ConfigureAwait(false);
        if (result.DeviceError) return new(field, Error: result.Status);
        result.Require();
        if (field.Check(info.AsSpan(0, result.Count)) is { } error) return new(field, Error: error);
        var slot = new byte[4];
        result = await access.ExchangeAsync(0xF003, 0, slot, name, token).ConfigureAwait(false);
        if (result.DeviceError) return new(field, Error: result.Status);
        result.Require(4);
        var handle = ReadUInt32LittleEndian(slot);
        return handle == 0 ? new(field, Error: "ADS 句柄无效") : new(field, handle);
    }

    /// <summary>下载新程序后不能复用旧符号地址和句柄。</summary>
    private async Task<byte> VersionAsync(CancellationToken token)
    {
        var version = new byte[1];
        var result = await access.ReadAsync(0xF008, 0, version, token).ConfigureAwait(false);
        result.Require(1);
        return version[0];
    }

    /// <summary>检查 SDK 主动报告的失效事件以及符号版本。</summary>
    public async Task CheckVersionAsync(CancellationToken token)
    {
        if (access.Invalidated || await VersionAsync(token).ConfigureAwait(false) != _version)
            throw new ChangedLayoutException("ADS 会话或符号版本已变化。");
    }

    /// <summary>不稳定连接必须重新建会话，保活只代表设备有响应。</summary>
    public async Task<(BatchKind Kind, IReadOnlyList<DriverSample> Samples)> ReadAsync(
        ReadIntent intent, string? id, CancellationToken token)
    {
        await CheckVersionAsync(token).ConfigureAwait(false);
        _state = await access.StateAsync(token).ConfigureAwait(false);
        if (intent == ReadIntent.Verify)
        {
            if (id == null || !_bindings.TryGetValue(id, out var field) || !field.Field.Readable)
                throw new ArgumentException("ADS 主动核对要求可读点。");
            var value = await _plan.VerifyAsync(field, _state, token).ConfigureAwait(false);
            await CheckVersionAsync(token).ConfigureAwait(false);
            return (BatchKind.Delta, [value]);
        }
        var inputs = _bindings.Values.Where(x => x.Field.Readable);
        var batch = Choose(intent, inputs);
        if (batch.Gap) return (batch.Kind, batch.Fields.Select(x =>
            new DriverSample(x.Field.Id, null, PointQuality.Bad, "ADS 通知缺口", clock.GetTimestamp()) { HasGap = true }).ToArray());
        if (batch.Kind == BatchKind.KeepAlive) return (batch.Kind, []);
        var values = await _plan.ReadAsync(batch.Fields, _state, token).ConfigureAwait(false);
        await CheckVersionAsync(token).ConfigureAwait(false);
        return (batch.Kind, values);
    }

    /// <summary>通知只标识值有变化。跨主机时钟无法证明新旧顺序，必须对涉及的点重新读取。</summary>
    private (BatchKind Kind, IEnumerable<BoundField> Fields, bool Gap) Choose(ReadIntent intent,
        IEnumerable<BoundField> inputs)
    {
        var (ids, gap) = _inbox.Take(_bindings);
        if (gap)
        {
            _refresh = true;
            return (BatchKind.Full, inputs, true);
        }
        if (_refresh || !options.Subscribe || intent == ReadIntent.Baseline)
        {
            _refresh = false;
            return (BatchKind.Full, inputs, false);
        }
        if (ids.Count == 0) return (BatchKind.KeepAlive, [], false);
        return (BatchKind.Delta, ids.Select(id => _bindings[id]), false);
    }

    /// <summary>站内写动作仅允许在运行态、句柄和类型均可信时执行。</summary>
    public async Task<uint> PrepareAsync(string id, CancellationToken token)
    {
        var binding = _bindings[id];
        if (binding.Error != null) throw new DriverRejectedException(binding.Error);
        if (await access.StateAsync(token).ConfigureAwait(false) != "Run")
            throw new DriverRejectedException("ADS 目标未处于 Run 状态。");
        await CheckVersionAsync(token).ConfigureAwait(false);
        return binding.Handle;
    }

    /// <summary>从此边界开始，通信异常只能保守记为结果未知。</summary>
    public Task<AdsReply> SendAsync(uint handle, byte[] data, CancellationToken token) =>
        access.WriteAsync(0xF005, handle, data, token);

    /// <summary>在有限的清理窗口内先删除通知，再释放符号句柄。断线时直接释放 SDK。</summary>
    public async ValueTask DisposeAsync()
    {
        access.Changed -= _inbox.Offer;
        using var cleanup = new CancellationTokenSource(Math.Min(options.Timeout, 500));
        try
        {
            foreach (var item in _bindings.Values)
                if (item.Subscription != 0) await access.RemoveAsync(item.Subscription, cleanup.Token).ConfigureAwait(false);
            var handle = new byte[4];
            foreach (var item in _bindings.Values.Where(x => x.Handle != 0))
            {
                WriteUInt32LittleEndian(handle, item.Handle);
                var result = await access.WriteAsync(0xF006, 0, handle, cleanup.Token).ConfigureAwait(false);
                if (result.Code != 0) logger.LogWarning("ADS 释放符号 {Path} 返回 {Status}", item.Field.Path, result.Status);
            }
        }
        catch (Exception e) { logger.LogWarning(e, "ADS 会话清理未全部完成。"); }
        finally { access.Dispose(); }
    }
}
