using System.Diagnostics;
using Opc.Ua;
using Opc.Ua.Client;

namespace Mugu.SharpHMI.OpcUa;

/// <summary>记录服务器实际修订的参数，便于现场诊断采集周期和队列。</summary>
public sealed record OpcUaSubscriptionInfo(double PublishingMs, uint KeepAliveCount,
    IReadOnlyDictionary<string, (double SamplingMs, uint QueueSize)> Items);

/// <summary>一个实例仅服务于一次会话。旧通道即使有迟到回调也无法污染新队列。</summary>
internal sealed class UaChanges(UaSettings settings, TimeProvider clock, ITelemetryContext telemetry)
{
    private readonly object _sync = new();
    private readonly Queue<Publication> _messages = new();
    private readonly Queue<DriverSample> _pending = new();
    private readonly Dictionary<uint, UaBinding> _handles = [];
    private readonly Dictionary<string, DriverSample> _latest = [];
    private readonly Dictionary<string, string> _rejected = [];
    private Subscription? _subscription;
    private bool _overflow;
    private bool _closed;
    private volatile bool _lost;
    private uint _previous;
    internal bool Lost => _lost;
    internal bool BaselineNeeded { get; private set; }
    internal OpcUaSubscriptionInfo? Info { get; private set; }

    /// <summary>以服务器监控项限额拆分，避免监听数量超过单次服务上限。</summary>
    internal async Task StartAsync(ISession session, UaBinding[] bindings, CancellationToken token)
    {
        var eligible = bindings.Where(b => b.Point.Readable && b.CanRead).ToArray();
        if (eligible.Length == 0) return;
        var sub = _subscription = new Subscription(telemetry)
        {
            PublishingInterval = settings.PublishMs, KeepAliveCount = 5, LifetimeCount = 30,
            PublishingEnabled = true, SequentialPublishing = true, FastDataChangeCallback = Receive,
            DisableMonitoredItemCache = true, MaxNotificationsPerPublish = 1024
        };
        sub.PublishStatusChanged += PublishState;
        session.AddSubscription(sub);
        await sub.CreateAsync(token).ConfigureAwait(false);
        var size = UaReader.Limit(settings.BatchSize, session.OperationLimits?.MaxMonitoredItemsPerCall ?? 0);
        foreach (var chunk in eligible.Chunk(size))
        {
            foreach (var b in chunk) Monitor(sub, b);
            await sub.ApplyChangesAsync(token).ConfigureAwait(false);
        }
        Info = new(sub.CurrentPublishingInterval, sub.CurrentKeepAliveCount,
            sub.MonitoredItems.Where(m => m.Status.Created).ToDictionary(m => m.DisplayName,
                m => (m.Status.SamplingInterval, m.Status.QueueSize)));
        foreach (var item in sub.MonitoredItems.Where(m => !m.Status.Created))
            _rejected[item.DisplayName] = $"0x{item.Status.Error?.StatusCode.Code:X8} 监控项未创建";
    }

    /// <summary>订阅未获准不能伪装成已订阅的良好质量，其他标签正常刷新。</summary>
    internal void MarkRejected(DriverSample[] values)
    {
        for (int index = 0; index < values.Length; index++)
        {
            var sample = values[index];
            if (_rejected.TryGetValue(sample.Id, out var reason))
                values[index] = sample with { Quality = PointQuality.Bad, NativeStatus = reason, Value = null };
        }
    }

    /// <summary>监控项失败只影响相应标签，保留其他成功订阅。</summary>
    private void Monitor(Subscription sub, UaBinding point)
    {
        var item = new MonitoredItem(telemetry)
        {
            DisplayName = point.Point.Id, StartNodeId = point.Node!, AttributeId = Attributes.Value,
            SamplingInterval = settings.SampleMs, MonitoringMode = MonitoringMode.Reporting,
            QueueSize = (uint)settings.QueueSize, DiscardOldest = true
        };
        lock (_sync) _handles.Add(item.ClientHandle, point);
        sub.AddItem(item);
    }

    /// <summary>SDK 先执行其重发机制，明确失效时交给站级流程重建会话。</summary>
    private void PublishState(Subscription subscription, PublishStateChangedEventArgs args)
    {
        if ((args.Status & (PublishStateChangedMask.Timeout | PublishStateChangedMask.SessionNotConnected)) != 0)
            _lost = true;
    }

    /// <summary>采集回调只入队，解码、排序和状态更新由站级串行任务负责。</summary>
    private void Receive(Subscription subscription, DataChangeNotification notification, IList<string> strings)
    {
        lock (_sync)
        {
            if (_closed || _overflow) return;
            if (_messages.Count >= settings.BufferSize) { _overflow = true; return; }
            _messages.Enqueue(new(notification.SequenceNumber, notification, clock.GetTimestamp()));
        }
    }

    /// <summary>独立的新读建立水位，迟到的旧通知不得覆盖写后核对结果。</summary>
    internal void Observe(IEnumerable<DriverSample> values, bool full)
    {
        foreach (var sample in values) _latest[sample.Id] = sample;
        if (full) BaselineNeeded = false;
    }

    /// <summary>写入开始后首个通知重新读取该点，杜绝先前入队的旧值。</summary>
    internal void Fence(string id) => _latest[id] = new DriverSample(id, null, PointQuality.Uncertain);

    /// <summary>相同标签的多次变化分批保留，空回调只报告保活。</summary>
    internal async Task<DriverSample[]> DrainAsync(UaReader reader, UaBinding[] bindings, CancellationToken token)
    {
        if (await HasGapAsync(token).ConfigureAwait(false)) return Gap(bindings);
        var result = new Dictionary<string, DriverSample>();
        List<UaBinding> refresh = [];
        while (_pending.TryPeek(out var item) && !result.ContainsKey(item.Id))
        {
            _pending.Dequeue();
            if (Ambiguous(item))
            {
                refresh.Add(bindings.First(b => b.Point.Id == item.Id));
            }
            result[item.Id] = item;
        }
        if (refresh.Count != 0)
        {
            var fresh = await reader.ValuesAsync(refresh, token).ConfigureAwait(false);
            foreach (var sample in fresh) result[sample.Id] = sample;
        }
        Observe(result.Values, false);
        return result.Values.ToArray();
    }

    /// <summary>时间倒退或无法和最近新读排序时，按目标再取新值。</summary>
    private bool Ambiguous(DriverSample sample)
    {
        if (!_latest.TryGetValue(sample.Id, out var last)) return false;
        if (last.ObservedAt == 0 || sample.ObservedAt < last.ObservedAt) return true;
        if (sample.SourceUtc == null || last.SourceUtc == null)
            return sample.ServerUtc == null || last.ServerUtc == null || sample.ServerUtc <= last.ServerUtc;
        return sample.SourceUtc < last.SourceUtc ||
            (sample.SourceUtc == last.SourceUtc && !Equals(sample.Value, last.Value));
    }

    /// <summary>缺口无法补齐时清空未确认的增量，下一轮强制取完整基线。</summary>
    private DriverSample[] Gap(UaBinding[] bindings)
    {
        lock (_sync)
        {
            _messages.Clear();
            _overflow = false;
        }
        _pending.Clear();
        _previous = 0;
        BaselineNeeded = true;
        return bindings.Where(b => b.Point.Readable).Select(b =>
            new DriverSample(b.Point.Id, null, PointQuality.Bad, "UA 订阅序号缺口或队列溢出", clock.GetTimestamp()) { HasGap = true }).ToArray();
    }

    /// <summary>按订阅自身序号去重，不能将原生序号直接当作全站代次。</summary>
    private async Task<bool> HasGapAsync(CancellationToken token)
    {
        Publication next;
        lock (_sync)
        {
            if (_overflow) return true;
            if (_pending.Count > 0 || !_messages.TryDequeue(out next)) return false;
        }
        if (next.Number == _previous && _previous != 0) return false;
        if (_previous != 0 && !await RecoverAsync(Next(_previous), next.Number, token).ConfigureAwait(false)) return true;
        _previous = next.Number;
        return !Decode(next);
    }

    /// <summary>UA 序列从最大值回到 1，零为尚未收到通知。</summary>
    internal static uint Next(uint sequence) => sequence == uint.MaxValue ? 1 : sequence + 1;

    /// <summary>补齐有限个缺口。无法获得的历史不会伪装成当前有效值。</summary>
    private async Task<bool> RecoverAsync(uint expected, uint target, CancellationToken token)
    {
        try
        {
            for (int count = 0; expected != target && count < 8; count++, expected = Next(expected))
            {
                var message = await _subscription!.RepublishAsync(expected, token).ConfigureAwait(false);
                if (message.SequenceNumber != expected) return false;
                var frames = message.NotificationData.Select(v => v.Body).OfType<DataChangeNotification>().ToArray();
                if (frames.Length == 0 || !frames.All(frame => Decode(new(expected, frame, clock.GetTimestamp()))))
                    return false;
            }
            return expected == target;
        }
        catch (ServiceResultException ex) when (ex.StatusCode is StatusCodes.BadMessageNotAvailable or
            StatusCodes.BadSequenceNumberUnknown or StatusCodes.BadServiceUnsupported)
        {
            Trace.TraceWarning("UA 无法补齐序号 {0}，原码 {1:X8}", expected, ex.StatusCode);
            return false;
        }
    }

    /// <summary>原生溢出位和未知句柄均意味着增量历史不完整。</summary>
    private bool Decode(Publication message)
    {
        foreach (var item in message.Data.MonitoredItems)
        {
            if (!_handles.TryGetValue(item.ClientHandle, out var binding) || item.Value.StatusCode.Overflow) return false;
            _pending.Enqueue(UaValues.Decode(binding.Point, item.Value, message.At));
        }
        return true;
    }

    /// <summary>先断开回调，再由 SDK 取消订阅和监控项。</summary>
    internal async Task CloseAsync(ISession session, CancellationToken token)
    {
        lock (_sync) _closed = true;
        if (_subscription is not { } sub) return;
        sub.FastDataChangeCallback = null;
        sub.PublishStatusChanged -= PublishState;
        try { await session.RemoveSubscriptionAsync(sub, token).ConfigureAwait(false); }
        finally { sub.Dispose(); }
    }

    /// <summary>附带本机接收时刻，排队延迟不能给样本续期。</summary>
    private readonly record struct Publication(uint Number, DataChangeNotification Data, long At);
}
