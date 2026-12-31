using Mugu.SharpHMI;

internal static partial class Program
{
    /// <summary>增量不包含的点和心跳均不能延寿，到期后依赖计算同步无效。</summary>
    private static async Task Acquire_DeltaAndHeartbeat_PreservesAges()
    {
        var clock = new TestClock();
        var stub = new ProtocolStub(clock);
        await using var app = await StartAsync(clock, stub);
        var prior = app.Snapshot["A.Limit"];
        clock.Advance(100);
        stub.Push(() => stub.Batch(BatchKind.Delta, stub.Current("Level", (ushort)750)));
        Check(await stub.WaitRequestAsync() == ReadIntent.Poll);
        Check(app.Snapshot["A.Limit"] == prior && Equals(app.Snapshot["Calc.Delta"].Value, 50m));
        clock.Advance(400);
        stub.Push(() => stub.Batch(BatchKind.KeepAlive));
        Check(await stub.WaitRequestAsync() == ReadIntent.Baseline);
        Check(app.Snapshot["A.Limit"] == prior);
        clock.Advance(500);
        app.CheckAge();
        Check(app.Snapshot["A.Limit"].IsGood);
        clock.Advance();
        app.CheckAge();
        Check(!app.Snapshot["A.Limit"].IsGood && !app.Snapshot["Calc.Delta"].IsGood);
        Check(app.Snapshot["A.Level"].IsGood && app.IsOnline("A") && !app.CanRequest("Apply"));
    }

    /// <summary>全量遗漏项为坏点，增量可疑项只保留原值，正常点独立刷新。</summary>
    private static async Task Acquire_MissingOrUncertainPoint_PropagatesQuality()
    {
        var clock = new TestClock();
        var stub = new ProtocolStub(clock);
        await using var app = await StartAsync(clock, stub);
        clock.Advance(10);
        stub.Push(() => stub.Batch(BatchKind.Full, stub.Current("Level", (ushort)722)));
        await stub.WaitRequestAsync();
        var missing = app.Snapshot["A.Limit"];
        Check(app.IsOnline("A") && missing.Quality == PointQuality.Bad && Equals(missing.Value, (ushort)800));
        Check(!app.Snapshot["Calc.Delta"].IsGood && !app.CanRequest("Apply"));
        clock.Advance(10);
        stub.Push(stub.Baseline);
        await stub.WaitRequestAsync();
        Check(app.Snapshot["Calc.Delta"].IsGood);
        var source = clock.GetUtcNow();
        stub.Push(() => stub.Batch(BatchKind.Delta,
            new DriverSample("Level", (ushort)999, PointQuality.Uncertain, "0x1234", clock.Advance(), source, source)));
        await stub.WaitRequestAsync();
        var suspect = app.Snapshot["A.Level"];
        Check(!suspect.IsGood && suspect.Quality == PointQuality.Uncertain && Equals(suspect.Value, (ushort)720));
        Check(suspect.NativeStatus == "0x1234" && suspect.SourceUtc == source && suspect.ServerUtc == source);
        Check(app.Snapshot["A.Limit"].IsGood && !app.Snapshot["Calc.Delta"].IsGood);
        stub.Push(() => stub.Batch(BatchKind.Delta, stub.Current("Limit", null)));
        await stub.WaitRequestAsync();
        Check(!app.Snapshot["A.Limit"].IsGood && !app.CanRequest("Apply"));
    }

    /// <summary>源时间、服务器时间和本机接收时刻必须独立，跨帧缺口只能由目标新读清除。</summary>
    private static async Task Acquire_MetadataAndGap_PropagatesAndClears()
    {
        var clock = new TestClock();
        var stub = new ProtocolStub(clock);
        await using var app = await StartAsync(clock, stub);
        var source = new DateTimeOffset(2026, 2, 14, 12, 13, 14, TimeSpan.Zero);
        var server = source.AddMilliseconds(28);
        var at = clock.Advance();
        var missing = new DriverSample("Level", null, PointQuality.Bad, "0xDEAD", at, source, server)
            { HasGap = true };
        stub.Push(() => stub.Batch(BatchKind.Delta, missing));
        await stub.WaitRequestAsync();
        var point = app.Snapshot["A.Level"];
        Check(!point.IsGood && point.HasGap && point.NativeStatus == "0xDEAD");
        Check(point.SourceUtc == source && point.ServerUtc == server && point.Newest == at);
        stub.Push(() => stub.Batch(BatchKind.Delta, stub.Current("Limit", (ushort)801)));
        await stub.WaitRequestAsync();
        Check(app.Snapshot["A.Level"] == point);
        stub.Push(stub.Baseline);
        await stub.WaitRequestAsync();
        var next = app.Snapshot["A.Level"];
        Check(next.IsGood && !next.HasGap && next.NativeStatus == "" && next.SourceUtc == null && next.ServerUtc == null);
    }

    /// <summary>同代迟到样本、逆序批次和旧代回调不能覆盖较新数据。</summary>
    private static async Task Acquire_StaleSequenceAndEpoch_DropsOldValues()
    {
        var clock = new TestClock();
        var stub = new ProtocolStub(clock);
        await using var app = await StartAsync(clock, stub);
        var first = app.Snapshot["A.Level"];
        stub.Push(() => stub.Batch(BatchKind.Delta,
            new DriverSample("Level", (ushort)1, ObservedAt: first.Newest - 1)));
        await stub.WaitRequestAsync();
        Check(app.Snapshot["A.Level"] == first);
        stub.Push(() => new DriverBatch(1, 1, BatchKind.Delta, [stub.Current("Level", (ushort)2)]));
        Check(await stub.WaitRequestAsync() == ReadIntent.Baseline);
        Check(!app.IsOnline("A") && !app.Snapshot["A.Level"].IsGood && Equals(app.Snapshot["A.Level"].Value, first.Value));
        stub.Epoch = 2;
        stub.Push(stub.Baseline);
        await stub.WaitRequestAsync();
        var current = app.Snapshot["A.Level"];
        Check(current.IsGood && current.Generation > first.Generation);
        stub.Push(() => new DriverBatch(1, 50, BatchKind.Full, [stub.Current("Level", (ushort)3)]));
        Check(await stub.WaitRequestAsync() == ReadIntent.Baseline);
        Check(!app.IsOnline("A") && Equals(app.Snapshot["A.Level"].Value, first.Value));
    }

    /// <summary>代次变更即使值保持相同，也不能让旧预览进入驱动。</summary>
    private static async Task Submit_NewEpoch_RejectsOldPreview()
    {
        var clock = new TestClock();
        var stub = new ProtocolStub(clock);
        await using var app = await StartAsync(clock, stub);
        var ticket = app.Preview("Apply", 85.5m);
        stub.Epoch++;
        Check(!app.IsOnline("A"));
        stub.Push(stub.Baseline);
        await stub.WaitRequestAsync();
        Check(app.Snapshot["A.Limit"].Generation > ticket.Generation);
        var attempt = app.SubmitAsync(ticket, true);
        stub.Push(stub.Baseline);
        Check((await attempt).State == WriteState.NotSent && stub.Writes == 0);
    }
}
