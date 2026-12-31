namespace Mugu.SharpHMI.Production;

/// <summary>以实例编号管理活动和已恢复待确认事件，保持同一规则多次越界的独立历史。</summary>
public sealed class AlarmService
{
    /// <summary>延时只依赖单调时钟，断线和阈值切换会清除计时。</summary>
    private sealed class Delay
    {
        public decimal? High { get; set; }
        public long? Start { get; set; }
    }

    private readonly object gate = new();
    private readonly Dictionary<string, AlarmRule> rules = [];
    private readonly Dictionary<string, Delay> delays = [];
    private readonly Dictionary<Guid, AlarmEvent> open = [];
    private readonly Queue<AlarmEvent> uncommitted = [];
    private readonly ProductionSession session;
    private readonly IProductionStore store;
    private readonly TimeProvider clock;
    internal bool HasBacklog => uncommitted.Count > 0;

    /// <summary>重启只恢复尚未闭环的原实例，活动状态等待下个完整样本复核。</summary>
    internal AlarmService(ProductionSession session, IProductionStore store, TimeProvider clock)
    {
        this.session = session;
        this.store = store;
        this.clock = clock;
        if (!session.PersistTelemetry) return;
        foreach (var item in store.Page<AlarmEvent>(Collection.AlarmEvents, int.MaxValue, subject: "Open"))
            open.Add(item.Id, item.Active ? item with { Unknown = true } : item);
    }

    /// <summary>注册时校验回差与延时，配置错误不进入采样循环。</summary>
    public void Register(AlarmRule rule)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rule.Id);
        if (rule.Deadband < 0 || rule.OnDelayMs < 0 || rule.OffDelayMs < 0)
            throw new ArgumentOutOfRangeException(nameof(rule));
        lock (gate)
        {
            rules.Add(rule.Id, rule);
            delays.Add(rule.Id, new());
        }
    }

    /// <summary>最高等级的未确认活动事件排在第一位，报警条与列表共用此排序。</summary>
    public IReadOnlyList<AlarmEvent> Open(string? group = null)
    {
        lock (gate) return open.Values.Where(x => group == null || x.Rule.Group == group)
            .OrderByDescending(x => x.Active).ThenByDescending(x => x.Rule.Severity == "High")
            .ThenBy(x => x.Acknowledged.HasValue).ThenByDescending(x => x.Time).ToArray();
    }

    /// <summary>历史仅展示归档实例，过滤后再分页。</summary>
    public IReadOnlyList<AlarmEvent> History(int limit, int offset = 0, string? station = null,
        string? severity = null, DateTimeOffset? since = null)
    {
        session.Require(Role.Viewer);
        if (station == null && severity == null)
            return store.Page<AlarmEvent>(Collection.AlarmEvents, limit, offset, "Closed", since);
        return store.Page<AlarmEvent>(Collection.AlarmEvents, int.MaxValue, subject: "Closed", since: since)
            .Where(x => (station == null || x.Rule.Device == station) &&
                (severity == null || x.Rule.Severity == severity)).Skip(offset).Take(limit).ToArray();
    }

    /// <summary>确认仅改变操作员字段，触发条件仍由下一帧采样判定。</summary>
    public void Acknowledge(Guid id, int sequence)
    {
        session.Require(Role.Operator);
        lock (gate)
        {
            if (!open.TryGetValue(id, out var item) || item.Sequence != sequence ||
                item.Acknowledged.HasValue || !item.Rule.RequireAck)
                throw new ProductionException("事件已变化，请重新选择。");
            var next = item with
            {
                Operator = session.CurrentUser.Name, Acknowledged = session.Now, Sequence = sequence + 1
            };
            var log = session.Log("Acknowledge", item.Rule.Id, id);
            if (session.PersistTelemetry) Commit(next, log);
            else store.Commit(log);
            Track(next);
        }
    }

    /// <summary>任何一次样本质量变化都参与处理，不能按 UI 刷新率合并。</summary>
    internal void Evaluate(IReadOnlyDictionary<string, decimal?> points, IReadOnlyDictionary<string, bool> links)
    {
        lock (gate)
        {
            Flush();
            foreach (var rule in rules.Values)
            {
                var connected = links.GetValueOrDefault(rule.Device);
                decimal? value = rule.Connection ? (connected ? 0 : 1) : connected ? points.GetValueOrDefault(rule.Point) : null;
                decimal? high = rule.HighPoint == null ? rule.High : points.GetValueOrDefault(rule.HighPoint);
                Evaluate(rule, value, high);
            }
        }
    }

    /// <summary>依据原规则及设备身份核对重启状态，无新样本时不假设设备恢复。</summary>
    private void Evaluate(AlarmRule rule, decimal? value, decimal? high)
    {
        var active = open.Values.SingleOrDefault(x => x.Active && x.Rule.Id == rule.Id && x.Rule.Device == rule.Device);
        var delay = delays[rule.Id];
        if (high != delay.High) delay.Start = null;
        delay.High = high;
        bool unknown = !value.HasValue || !high.HasValue;
        if (active != null && active.Unknown != unknown)
        {
            active = active with { Unknown = unknown, Sequence = active.Sequence + 1 };
            Transition(active);
        }
        if (unknown)
        {
            delay.Start = null;
            return;
        }
        if (!Elapsed(rule, delay, active != null, value!.Value, high!.Value)) return;
        Transition(active == null
            ? new AlarmEvent(Guid.NewGuid(), rule, session.Now, value.Value, high.Value)
            : active with { Recovered = session.Now, Sequence = active.Sequence + 1 });
    }

    /// <summary>无回差时恢复必须严格低于上限，避免边界反复触发。</summary>
    private bool Elapsed(AlarmRule rule, Delay delay, bool active, decimal value, decimal high)
    {
        bool hit = rule.FaultCode.HasValue ? rule.FaultCode.Value == value : value >= high;
        bool clear = rule.FaultCode.HasValue || rule.Deadband == 0 ? !hit : value <= high - rule.Deadband;
        if (!(active ? clear : hit))
        {
            delay.Start = null;
            return false;
        }
        var now = clock.GetTimestamp();
        delay.Start ??= now;
        var required = active ? rule.OffDelayMs : rule.OnDelayMs;
        if (clock.GetElapsedTime(delay.Start.Value, now).TotalMilliseconds < required) return false;
        delay.Start = null;
        return true;
    }

    /// <summary>根据事件状态维护当前可处理集合。</summary>
    private void Track(AlarmEvent item)
    {
        if (item.Open) open[item.Id] = item;
        else open.Remove(item.Id);
    }

    /// <summary>内存状态先行，存储失败时保留有限的待写入历史并报告缺口风险。</summary>
    private void Transition(AlarmEvent item)
    {
        Track(item);
        if (!session.PersistTelemetry) return;
        if (uncommitted.Count == 512) uncommitted.Dequeue();
        uncommitted.Enqueue(item);
        Flush();
    }

    /// <summary>按事件编号和序号幂等恢复，不能为离线区间伪造新告警。</summary>
    private void Flush()
    {
        try
        {
            while (uncommitted.TryPeek(out var item))
            {
                Commit(item);
                uncommitted.Dequeue();
            }
        }
        catch (StorageException ex) { session.StorageFailed(ex); }
    }

    /// <summary>实例、状态流水和人员操作放入同一个事务。</summary>
    private void Commit(AlarmEvent item, Change? log = null)
    {
        var key = item.Id.ToString("N");
        var changes = new List<Change>
        {
            new(Collection.AlarmEvents, key, item, item.Time, item.Open ? "Open" : "Closed"),
            new(Collection.AlarmTransitions, $"{key}:{item.Sequence}", item, session.Now, item.Rule.Id)
        };
        if (log != null) changes.Add(log);
        store.Commit(changes.ToArray());
    }
}
