using Mugu.SharpHMI.Production;
using Mugu.SharpHMI.Production.Wpf;
using static Fixtures;
using Point = Mugu.SharpHMI.Sample;
using PointQuality = Mugu.SharpHMI.PointQuality;

/// <summary>使用实际生产快照入口验证通知缺口，不依赖 SDK 或实体设备。</summary>
internal static class NotificationTests
{
    private const string Ads = "ADS 通知缺口";
    private const string Ua = "UA 订阅序号缺口或队列溢出";

    /// <summary>正常采样间隔内的短暂缺口也要留痕，坏质量末值不能恢复告警。</summary>
    public static void Update_GapBetweenSamples_KeepsAlarmUnknown()
    {
        var clock = new TestClock();
        using var session = Session(clock: clock, sampleInterval: TimeSpan.FromSeconds(10));
        session.Alarms.Register(new("高液位", "A", "A.Level", "High", High: 80));
        Push(session, new(90, ""));
        var alarm = session.Alarms.Open().Single();
        clock.Tick = 100;
        Push(session, new(1, Ads) { NativeStatus = Ads });
        Check(!session.HistoryGap && Gaps(session).Count == 0);
        Check(session.Alarms.Open().Single().Unknown);
        Push(session, new(1, "") { Quality = PointQuality.Uncertain });
        Check(session.Alarms.Open().Single().Active && !session.HistoryGap);
        clock.Tick = 200;
        Push(session, Missing(Ads));
        Check(session.HistoryGap && session.CanWrite);
        Check(session.Alarms.Open().Single() is { Active: true, Unknown: true } open && open.Id == alarm.Id);
        Check(session.History("A.Level").Last().Value == null);
        Check(session.History("B.Level").Count == 1);
        Check(Gaps(session).Single().Detail.Contains(Ads));
        clock.Tick = 300;
        Push(session, new(70, ""));
        Check(session.Alarms.Open().Single() is { Active: false, Unknown: false } restored && restored.Id == alarm.Id);
    }

    /// <summary>同站多个点和重复全量快照只记录一次，恢复后新缺口重新计数。</summary>
    public static void Update_SimultaneousLoss_RecordsOneEventPerStation()
    {
        using var session = Session();
        Push(session, Missing(Ads), Missing(Ua), Missing(Ads));
        Push(session, Missing(Ads), Missing(Ua), Missing(Ads));
        var logs = Gaps(session);
        Check(logs.Count == 2 && logs.All(entry => entry.Actor == "System"));
        Check(logs.Single(entry => entry.Detail.Contains(Ads)).Detail.Contains("2 个点"));
        Check(logs.Single(entry => entry.Detail.Contains(Ua)).Detail.Contains("B.Level"));
        Push(session, new(90, ""), Missing(Ua));
        Push(session, Missing("新驱动原生码"), Missing(Ua));
        Check(Gaps(session).Count == 3 && Gaps(session).Any(entry => entry.Detail.Contains("新驱动原生码")));
    }

    /// <summary>存储停用期间收到的缺口，在恢复后仍能查到原始站和原因。</summary>
    public static void Update_StorageUnavailable_RetainsPendingGap()
    {
        var storage = new StoreStub(new SqliteStore(FilePath()));
        using var session = Session(store: storage);
        storage.Fail = true;
        Push(session, Missing(Ua));
        Check(session.HistoryGap && !session.CanWrite);
        storage.Fail = false;
        Push(session, new(90, ""));
        Check(session.Healthy && Gaps(session).Count(entry => entry.Detail.Contains(Ua)) == 1);
    }

    /// <summary>显式标记是唯一判定依据，保留的旧值仅用于故障诊断。</summary>
    private static Point Missing(string code) => new(1, code) { NativeStatus = code, HasGap = true };

    /// <summary>模拟引擎每次通知携带全部站的最新快照。</summary>
    private static void Push(ProductionSession session, Point first, Point? other = null, Point? extra = null)
    {
        var samples = new Dictionary<string, Point> { ["A.Level"] = first, ["B.Level"] = other ?? new(20, "") };
        if (extra != null) samples["A.Pressure"] = extra;
        var links = new Dictionary<string, bool> { ["A"] = true, ["B"] = true, ["PLC_A"] = true, ["PLC_B"] = true };
        ProductionResources.UpdateSnapshot(session, samples, links);
    }

    /// <summary>从持久化操作日志查询实际归档结果。</summary>
    private static List<OperationLog> Gaps(ProductionSession session) =>
        session.Records.Operations(50).Where(log => log.Action == "HistoryGap").ToList();
}
