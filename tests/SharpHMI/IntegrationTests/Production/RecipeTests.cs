using Mugu.SharpHMI.Production;
using static Fixtures;

/// <summary>覆盖版本、并发、重复点击、设备确认与已发送未决状态。</summary>
internal static class RecipeTests
{
    private const string Id = "TankLimits";

    /// <summary>提交单个可写字段的本地版本。</summary>
    private static Recipe Publish(ProductionSession session, decimal value, int edit = 0)
    {
        var draft = session.Recipes.Save(Id, "测试", new Dictionary<string, decimal> { ["BHigh"] = value }, edit);
        return session.Recipes.Publish(Id, draft.Edit);
    }

    /// <summary>不允许覆盖版本，发布和预览不产生写入。</summary>
    public static void Publish_RestoreAndConflicts_CreatesNewVersion()
    {
        var plant = new Plant();
        using var session = Session(actions: plant.Actions);
        Reject<ProductionException>(() => Publish(session, 85.55m));
        var recipes = session.Recipes;
        Check(Publish(session, 80).Version == 1);
        Reject<ProductionException>(() => Publish(session, 85));
        Check(Publish(session, 85.5m, 2).Version == 2);
        var preview = recipes.Preview(Id, 2);
        Check(preview.Changes.Single().Preview.Encoded == 855 && plant.Writes == 0);
        plant.Limit = 825;
        Reject<ProductionException>(() => recipes.ApplyAsync(preview.Id).GetAwaiter().GetResult());
        Check(plant.Writes == 0);
        preview = recipes.Preview(Id, 2);
        Check(recipes.ApplyAsync(preview.Id).Result.Single().Result.Status == ApplyStatus.Readback);
        Reject<ProductionException>(() => recipes.ApplyAsync(preview.Id).GetAwaiter().GetResult());
        Check(plant.Writes == 1);
        var restored = recipes.Restore(Id, 1, 4);
        Check(recipes.Publish(Id, restored.Edit).Version == 3);
        Check(Publish(session, 91, 6).Version == 4 && recipes.Versions(Id).Count == 4);
        Check(recipes.Versions(Id)[1].Values["BHigh"] == 80);
        session.Login("viewer", "ok");
        Reject<UnauthorizedAccessException>(() => recipes.Preview(Id, 4));
    }

    /// <summary>不同站独立执行，一站超时不回退，不重发。</summary>
    public static void ApplyAsync_PartialAndReconnect_DoesNotReplay()
    {
        var path = FilePath();
        var plant = new Plant { FailB = true };
        using (var session = Session(path, plant.Actions))
        {
            var recipes = session.Recipes;
            recipes.Register(new("Dual", 1,
                [new("Speed", "泵速", "%", "A", 0, 100, 0), new("High", "高限", "%", "B", 1, 100, 1)]));
            recipes.Save("Dual", "批次", new Dictionary<string, decimal> { ["Speed"] = 75, ["High"] = 85.5m }, 0);
            recipes.Publish("Dual", 1);
            var rows = recipes.ApplyAsync(recipes.Preview("Dual", 1).Id).Result;
            Check(rows[0].Result.Status == ApplyStatus.Effective && rows[1].Result.Status == ApplyStatus.Unknown);
            Reject<ProductionException>(() => recipes.Preview("Dual", 1));
        }
        using var next = Session(path, plant.Actions);
        Check(next.Recipes.Results(true).Count == 1);
        Check(next.Recipes.ReconcileAsync().Result.Single().Pending);
        plant.Limit = 855;
        Check(next.Recipes.ReconcileAsync().Result.Single().Result.Status == ApplyStatus.Readback);
        Check(plant.Writes == 2 && next.Recipes.Results(true).Count == 0);
    }

    /// <summary>独立参数实际值有差异时，不能用过期证据或未经核对的参数解除锁定。</summary>
    public static void AcceptDifference_ChangedDuringReview_RequiresFreshEvidence()
    {
        var plant = new Plant { FailB = true };
        using var session = Session(actions: plant.Actions);
        var service = session.Recipes;
        Publish(session, 87);
        var item = service.ApplyAsync(service.Preview(Id, 1).Id).Result.Single();
        Reject<ProductionException>(() => service.AcceptDifference(item.Key, item.Change.Preview));
        var first = service.ReconcileAsync().Result.Single();
        plant.Limit = 830;
        Reject<ProductionException>(() => service.AcceptDifference(first.Key, first.Observation!));
        var latest = service.ReconcileAsync().Result.Single();
        service.AcceptDifference(latest.Key, latest.Observation!);
        Check(service.Results(true).Count == 0 && plant.Writes == 1);
        Check(service.Results().Single().Result.Status == ApplyStatus.ReviewedDifference);
    }

    /// <summary>先要求具备原子协议，再分别检验暂存拒绝和设备确认。</summary>
    public static void ApplyAsync_AtomicContract_RequiresProof()
    {
        var plant = new Plant();
        var device = new AtomicDevice();
        foreach (var enabled in new[] { false, true })
        {
            using var session = Session(actions: plant.Actions with { Commit = enabled ? device : null });
            var service = session.Recipes;
            service.Register(new("Atomic", 1, [new("High", "高限", "%", "B", 1, 100, 1)], true));
            service.Save("Atomic", "原子", new Dictionary<string, decimal> { ["High"] = 90 }, 0);
            service.Publish("Atomic", 1);
            if (!enabled)
            {
                Reject<ProductionException>(() => service.Preview("Atomic", 1));
                continue;
            }
            Check(service.ApplyAsync(service.Preview("Atomic", 1).Id).Result.Single().Result.Status == ApplyStatus.Rejected);
            device.Allow = true;
            Check(service.ApplyAsync(service.Preview("Atomic", 1).Id).Result.Single().Result.Status == ApplyStatus.Effective);
            Check(device.Commits == 1 && plant.Writes == 0);
        }
    }

    /// <summary>结果记录失败时保留发送意图，下一实例只能核对设备。</summary>
    public static void ApplyAsync_InterruptAfterIntent_HoldsRequest()
    {
        var path = FilePath();
        var plant = new Plant();
        var storage = new StoreStub(new SqliteStore(path)) { FailCompleted = true };
        using (var session = Session(actions: plant.Actions, store: storage))
        {
            Publish(session, 90);
            var preview = session.Recipes.Preview(Id, 1);
            Reject<StorageException>(() => session.Recipes.ApplyAsync(preview.Id).GetAwaiter().GetResult());
        }
        using var next = Session(path, plant.Actions);
        Check(next.Recipes.Results(true).Single().Result.Status == ApplyStatus.Sending);
        Check(next.Recipes.ReconcileAsync().Result.Single().Result.Status == ApplyStatus.Readback);
        Check(plant.Writes == 1);
    }

    /// <summary>独立模拟设备平台对暂存与回执的支持。</summary>
    private sealed class AtomicDevice : IDeviceCommit
    {
        public int Commits { get; private set; }
        public bool Allow { get; set; }
        private Guid staged;

        /// <summary>仅 B 站支持批量提交。</summary>
        public bool Supports(string station) => station == "PLC_B";
        /// <summary>保留暂存请求 ID。</summary>
        public Task<bool> StageAsync(Guid id, IReadOnlyList<Difference> fields, CancellationToken token)
        {
            staged = id;
            return Task.FromResult(Allow);
        }
        /// <summary>提交必须匹配原暂存请求。</summary>
        public Task CommitAsync(string station, Guid requestId, CancellationToken token)
        {
            Check(staged == requestId);
            Commits++;
            return Task.CompletedTask;
        }
        /// <summary>以同一请求号核对结果。</summary>
        public Task<ApplyResult> QueryAsync(string station, Guid requestId, CancellationToken token)
        {
            Check(staged == requestId);
            return Task.FromResult(new ApplyResult(ApplyStatus.Effective, "已生效"));
        }
    }
}
