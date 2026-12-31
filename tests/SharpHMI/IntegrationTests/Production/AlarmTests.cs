using Mugu.SharpHMI.Production;
using static Fixtures;

/// <summary>使用明确时间边界验证告警状态，避免真实时间等待。</summary>
internal static class AlarmTests
{
    /// <summary>把阈值、值和站点状态放入同一帧。</summary>
    private static void Push(ProductionSession session, TestClock clock, int ms,
        decimal? level, decimal limit = 85.5m, bool connected = true)
    {
        clock.Tick = ms;
        session.Update(new Dictionary<string, decimal?>
        {
            ["Calc.BHighPercent"] = limit, ["Calc.BPercent"] = level
        }, new Dictionary<string, bool> { ["PLC_A"] = true, ["PLC_B"] = connected });
    }

    /// <summary>达到阈值和回差边界才触发，旧事件的确认不能改变新事件。</summary>
    public static void Evaluate_RuleTransitions_PreservesEventIdentity()
    {
        var clock = new TestClock();
        using var session = Session(clock: clock);
        var alarms = session.Alarms;
        Push(session, clock, 0, 86, 85);
        Push(session, clock, 1999, 85.5m);
        Push(session, clock, 3998, 86);
        Check(alarms.Open().Count == 0);
        Push(session, clock, 3999, 85.5m);
        var first = alarms.Open().Single();
        Push(session, clock, 4000, 83.5m);
        Push(session, clock, 4999, 83.5m);
        Check(alarms.Open().Single().Active);
        Push(session, clock, 5000, 83.5m);
        var recovered = alarms.Open().Single();
        Check(!recovered.Active);
        Push(session, clock, 5001, 89);
        Push(session, clock, 7001, 89);
        Reject<ProductionException>(() => alarms.Acknowledge(first.Id, first.Sequence));
        alarms.Acknowledge(recovered.Id, recovered.Sequence);
        var next = alarms.Open().Single();
        Check(next.Id != first.Id && next.Active && next.Acknowledged == null);
        alarms.Acknowledge(next.Id, next.Sequence);
        Push(session, clock, 7100, 80);
        Push(session, clock, 8100, 80);
        Check(alarms.Open().Count == 0 && alarms.History(10, station: "PLC_B").Count == 2);
    }

    /// <summary>实时会话跳过旧事件和采样清理，确认仍写入操作审计。</summary>
    public static void Update_LiveOnly_PreservesAuditAndExistingData()
    {
        var path = FilePath();
        var clock = new TestClock();
        using (var original = Session(path, clock: clock))
        {
            Push(original, clock, 0, 90);
            Push(original, clock, 2000, 90);
        }
        var store = new SqliteStore(path);
        var tables = new[] { Collection.AlarmEvents, Collection.AlarmTransitions, Collection.SampleHistory };
        var originalRows = tables.SelectMany(t => store.Browse(t, 100, 0)).ToArray();
        using var live = Session(store: store, clock: clock, persistTelemetry: false);
        Check(live.Alarms.Open().Count == 0);
        Push(live, clock, 3000, 90);
        Push(live, clock, 5000, 90);
        var alarm = live.Alarms.Open().Single();
        live.Alarms.Acknowledge(alarm.Id, alarm.Sequence);
        Check(live.Records.Operations(1).Single() is { Action: "Acknowledge" } log && log.Id == alarm.Id);
        Push(live, clock, 6000, 80);
        Push(live, clock, 7000, 80);
        Check(live.Alarms.Open().Count == 0);
        Check(originalRows.Length > 0 && originalRows.SequenceEqual(tables.SelectMany(t => store.Browse(t, 100, 0))));
    }

    /// <summary>重启后活动事件保留，断线另建连接告警，绝不以断线代替恢复。</summary>
    public static void Update_RebootAndDisconnect_RetainsOpenEvents()
    {
        var path = FilePath();
        var clock = new TestClock();
        Guid id;
        using (var session = Session(path, clock: clock))
        {
            Push(session, clock, 0, 90);
            Push(session, clock, 2000, 90);
            id = session.Alarms.Open().Single().Id;
        }
        using var next = Session(path, clock: clock);
        Check(next.Alarms.Open().Single().Unknown);
        Push(next, clock, 2500, null, connected: false);
        Push(next, clock, 3500, null, connected: false);
        Check(next.Alarms.Open().Count == 2 && next.Alarms.Open().Single(x => x.Id == id).Unknown);
        Push(next, clock, 4000, 90);
        Check(next.Alarms.Open().Single(x => x.Active).Id == id && !next.Alarms.Open().Single(x => x.Active).Unknown);
    }
}
