using Mugu.SharpHMI;

internal static partial class Program
{
    /// <summary>候选值与缓存恰好相等时仍需真实新证据，过早的样本不能升级写入状态。</summary>
    private static async Task Submit_StaleIdenticalEvidence_DoesNotProveReadback()
    {
        var clock = new TestClock();
        var stub = new ProtocolStub(clock);
        await using var app = await StartAsync(clock, stub, false);
        var original = app.Snapshot["A.Limit"];
        var ticket = app.Preview("Apply", 80m);
        Check(Equals(ticket.Value, original.Value));
        stub.Evidence = id => stub.Batch(BatchKind.Delta,
            new DriverSample(id, ticket.Value, ObservedAt: clock.GetTimestamp() - 1));
        var received = await app.SubmitAsync(ticket, true);
        Check(received.State == WriteState.Acknowledged && stub.Verifications == 1);
        Check(!app.IsOnline("A") && stub.Writes == 1);
    }

    /// <summary>明确拒绝和发送前取消没有主动回读，成功应答才读取当前目标。</summary>
    private static async Task Submit_ConfirmedEvidence_PreservesStatusAndCounts()
    {
        var clock = new TestClock();
        var stub = new ProtocolStub(clock);
        await using var app = await StartAsync(clock, stub, false);
        var cancelled = await app.SubmitAsync(app.Preview("Apply", 85m), false);
        Check(cancelled.State == WriteState.NotSent && stub.Writes == 0);
        try { app.Preview("Apply", 100.1m); throw new InvalidOperationException("原生预检应拒绝候选值"); }
        catch (ArgumentOutOfRangeException) { Check(stub.Writes == 0); }
        stub.WriteState = DriverWriteState.Rejected;
        var refused = await app.SubmitAsync(app.Preview("Apply", 85m), true);
        Check(refused.State == WriteState.Rejected && refused.Detail.Contains("0x1234") && stub.Verifications == 0);
        Check(refused.Driver == "Fixture" && refused.Generation > 0 && refused.Quality == PointQuality.Good);
        Check(app.CanRequest("Apply") && !app.RequiresReview("A.Limit"));
        stub.WriteState = DriverWriteState.NotSent;
        Check((await app.SubmitAsync(app.Preview("Apply", 85m), true)).State == WriteState.NotSent);
        Check(app.CanRequest("Apply") && stub.Verifications == 0);
        stub.WriteState = DriverWriteState.Acknowledged;
        var ticket = app.Preview("Apply", 85.5m);
        var result = await app.SubmitAsync(ticket, true);
        Check(result.State == WriteState.Readback && result.Id == stub.LastId && stub.LastEpoch == stub.Epoch);
        Check(stub.Verifications == 1 && Equals(stub.LastValue, (ushort)855));
        Check((await app.SubmitAsync(ticket, true)).State == WriteState.NotSent && stub.Writes == 3);
    }

    /// <summary>结果不明后即使重新获得好样本也不能自动解除未决状态。</summary>
    private static async Task Submit_UnknownResult_RequiresExplicitReview()
    {
        var clock = new TestClock();
        var stub = new ProtocolStub(clock) { WriteState = DriverWriteState.Unknown };
        var policy = new ReviewPolicy();
        await using var app = await StartAsync(clock, stub, true, policy);
        var priorVersion = app.Snapshot["A.Limit"].Version;
        var pending = app.SubmitAsync(app.Preview("Apply", 85.5m), true);
        stub.Push(stub.Baseline);
        Check((await pending).State == WriteState.Unknown && stub.Writes == 1 && stub.Verifications == 0);
        Check(app.RequiresReview("A.Limit") && !app.CanRequest("Apply"));
        Check(await stub.WaitRequestAsync() == ReadIntent.Baseline);
        stub.Epoch++;
        stub.Push(stub.Baseline);
        await stub.WaitRequestAsync();
        Check(app.IsOnline("A") && !app.CanRequest("Apply") && stub.Writes == 1);
        Check(!app.Reconcile("A.Limit", priorVersion));
        var version = app.Snapshot["A.Limit"].Version;
        policy.Allowed = false;
        Check(!app.Reconcile("A.Limit", version));
        policy.Allowed = true;
        Check(app.Reconcile("A.Limit", version) && !app.RequiresReview("A.Limit") && app.CanRequest("Apply"));
        Check(stub.Writes == 1 && policy.Log.Count >= 3);
    }

    /// <summary>重启时恢复未决锁，读写点与只写点的解除证据不能混用。</summary>
    private static async Task Reconcile_RestoredAndWriteOnly_RequiresEvidence()
    {
        var clock = new TestClock();
        var policy = new ReviewPolicy { Restored = true };
        var stub = new ProtocolStub(clock);
        await using var app = await StartAsync(clock, stub, false, policy);
        Check(!app.CanRequest("Apply") && app.RequiresReview("A.Limit"));
        Check(!app.ReconcileWriteOnly("A.Limit", "独立反馈"));
        Check(app.Reconcile("A.Limit", app.Snapshot["A.Limit"].Version) && stub.Writes == 0);
        var writeOnly = new ProtocolStub(clock);
        await using var other = await StartAsync(clock, writeOnly, false, policy, true);
        Check(other.RequiresReview("A.Limit") && !other.CanRequest("Apply"));
        Check(!other.Reconcile("A.Limit", other.Snapshot["A.Limit"].Version));
        Check(other.ReconcileWriteOnly("A.Limit", "已核实设备独立反馈"));
        var result = await other.SubmitAsync(other.Preview("Apply", 85m), true);
        Check(result.State == WriteState.Acknowledged && writeOnly.Verifications == 0);
    }

    /// <summary>切代后尚未刷新或已经过期的相同版本都不应通过核对。</summary>
    private static async Task Reconcile_ExpiredOrChangedEpoch_RejectsSnapshot()
    {
        foreach (bool changeEpoch in new[] { true, false })
        {
            var clock = new TestClock();
            var stub = new ProtocolStub(clock);
            var policy = new ReviewPolicy { Restored = true };
            await using var app = await StartAsync(clock, stub, false, policy);
            var previous = app.Snapshot["A.Limit"];
            if (changeEpoch) stub.Epoch++;
            else clock.Advance(120001);
            Check(!app.Reconcile("A.Limit", previous.Version));
            Check(app.RequiresReview("A.Limit") && stub.Writes == 0 && policy.Log.Count == 0);
        }
    }

    /// <summary>模拟持久化审计返回的待核对目标和运行期权限变化。</summary>
    private sealed class ReviewPolicy : IWritePolicy
    {
        public bool Restored { get; init; }
        public bool Allowed { get; set; } = true;
        public string Operator => "测试员";
        public List<string> Log { get; } = [];

        /// <summary>同一测试中可撤销复核权限。</summary>
        public bool Authorize(string target, string action) => Allowed;

        /// <summary>只为可写目标恢复未决状态。</summary>
        public bool RequiresReview(string target) => Restored && target == "A.Limit";

        /// <summary>仅在测试内存中记录操作顺序。</summary>
        public void Record(Guid requestId, string target, string status) => Log.Add(status);
    }
}
