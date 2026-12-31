namespace Mugu.SharpHMI.Production;

/// <summary>一批请求串行落盘和执行，任何站状态不明确时停止后续请求。</summary>
internal sealed class RecipeDispatcher(ProductionSession session, IProductionStore store, DeviceActions actions)
{
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>新下发不得覆盖尚未核对的同一目标。</summary>
    internal void CheckPending(IReadOnlyList<Difference> changes)
    {
        var pending = store.Page<TargetResult>(Collection.RecipeTargets, int.MaxValue, subject: "Pending");
        if (pending.Any(x => changes.Any(c => x.Change.Preview.Target == c.Preview.Target)))
            throw new ProductionException("设备存在待核对请求，请先核对。");
    }

    /// <summary>统一预检所有目标，开始发送前记录其初始状态。</summary>
    internal async Task<IReadOnlyList<TargetResult>> ApplyAsync(RecipePreview preview,
        long identity, bool atomic, CancellationToken token)
    {
        if (!await gate.WaitAsync(0, token)) throw new ProductionException("已有配方正在执行。");
        try
        {
            CheckPending(preview.Changes);
            Verify(preview.Changes, identity);
            var rows = Begin(preview, atomic);
            foreach (var group in rows.GroupBy(x => x.RequestId))
            {
                if (token.IsCancellationRequested) break;
                var targets = group.ToArray();
                Verify(targets.Select(x => x.Change), identity);
                var result = await DispatchAsync(targets, identity, token);
                if (result.Status is not (ApplyStatus.Effective or ApplyStatus.Readback)) break;
                if (atomic && result.Status != ApplyStatus.Effective) break;
            }
            return rows.Select(x => store.Find<TargetResult>(Collection.RecipeTargets, x.Key)!).ToArray();
        }
        finally { gate.Release(); }
    }

    /// <summary>比较同一个动作产生的完整目标快照，避免跨代次重用预览。</summary>
    private void Verify(IEnumerable<Difference> fields, long identity)
    {
        session.Require(Role.Operator);
        if (session.IdentityVersion != identity) throw new ProductionException("操作员已变化。");
        foreach (var field in fields)
            if (field.Preview != actions.Preview(field.Field.ApplyAction, field.Value))
                throw new ProductionException($"{field.Preview.Target} 已变化，请重新预览。");
    }

    /// <summary>为每一站生成稳定的提交号，独立写时每一项都有自己的子请求。</summary>
    private TargetResult[] Begin(RecipePreview preview, bool atomic)
    {
        var execution = new Execution(preview.Id, preview.Recipe.DefinitionId, preview.Recipe.Version,
            preview.User, session.Now, atomic);
        var requestIds = preview.Changes.Select(x => x.Station).Distinct().ToDictionary(x => x, _ => Guid.NewGuid());
        var rows = preview.Changes.Select(change => new TargetResult(preview.Id,
            atomic ? requestIds[change.Station] : Guid.NewGuid(), change, new(ApplyStatus.NotSent, ""),
            session.Now, atomic)).ToArray();
        store.Commit([new(Collection.RecipeExecutions, preview.Id.ToString("N"), execution,
            session.Now, execution.Definition, 0), session.Log("Apply", execution.Definition, preview.Id),
            .. rows.Select(Record)]);
        return rows;
    }

    /// <summary>发送意图先落盘，网络异常一律保守记录为未知。</summary>
    private async Task<ApplyResult> DispatchAsync(TargetResult[] rows, long identity, CancellationToken token)
    {
        var first = rows[0];
        Save(rows, new(ApplyStatus.Sending, ""));
        ApplyResult result;
        try
        {
            result = first.Atomic
                ? await CommitAsync(rows, identity, token)
                : await actions.WriteAsync(first.Change.Field.ApplyAction, first.Change.Value,
                    first.Change.Preview, first.RequestId, token);
            if (first.Atomic && result.Status is ApplyStatus.Acknowledged or ApplyStatus.Readback)
                result = new(ApplyStatus.Unknown, result.Detail);
        }
        catch (Exception ex)
        {
            session.ReportError(ex);
            result = new(ApplyStatus.Unknown, ex.GetType().Name);
        }
        Save(rows, result);
        return result;
    }

    /// <summary>仅在暂存校验成功且操作者仍有效时执行一次提交。</summary>
    private async Task<ApplyResult> CommitAsync(TargetResult[] rows, long identity, CancellationToken token)
    {
        var provider = actions.Commit!;
        var key = rows[0].RequestId;
        var station = rows[0].Change.Station;
        var changes = rows.Select(x => x.Change).ToArray();
        if (!provider.Supports(station) || !await provider.StageAsync(key, changes, token))
            return new(ApplyStatus.Rejected, "暂存校验未通过");
        Verify(changes, identity);
        await provider.CommitAsync(station, key, token);
        return await provider.QueryAsync(station, key, token);
    }

    /// <summary>重启或断线后一律只查询，无法证明一致时保持未知。</summary>
    internal async Task<IReadOnlyList<TargetResult>> ReconcileAsync(CancellationToken token)
    {
        session.Require(Role.Operator);
        if (!await gate.WaitAsync(0, token)) throw new ProductionException("请等待当前操作完成。");
        try
        {
            var rows = store.Page<TargetResult>(Collection.RecipeTargets, int.MaxValue, subject: "Pending");
            foreach (var batch in rows.GroupBy(x => x.RequestId))
            {
                var first = batch.First();
                var (result, observation) = await QueryAsync(first, token);
                Save(batch.Select(x => x with { Observation = observation }).ToArray(), result);
            }
            return rows.Select(x => store.Find<TargetResult>(Collection.RecipeTargets, x.Key)!).ToArray();
        }
        finally { gate.Release(); }
    }

    /// <summary>只有独立参数能用实际回读替代请求号核对，且不推定工艺采纳。</summary>
    private async Task<(ApplyResult, TargetPreview?)> QueryAsync(TargetResult item, CancellationToken token)
    {
        if (item.Atomic && actions.Commit?.Supports(item.Change.Station) == true)
        {
            var evidence = await actions.Commit.QueryAsync(item.Change.Station, item.RequestId, token);
            if (evidence.Status is ApplyStatus.Effective or ApplyStatus.Rejected) return (evidence, null);
        }
        if (!item.Atomic)
        {
            var latest = actions.Preview(item.Change.Field.ApplyAction, item.Change.Value);
            if (latest.Target == item.Change.Preview.Target && latest.Original == item.Change.Preview.Encoded)
                return (new(ApplyStatus.Readback, "已核对设备当前值"), latest);
            if (latest.Target == item.Change.Preview.Target)
                return (new(ApplyStatus.Unknown, $"当前值 {latest.Original}，与目标值不符"), latest);
        }
        return (new(ApplyStatus.Unknown, "缺少确认依据"), null);
    }

    /// <summary>仅在工程师已看到差异、实际值未再改变时解除本地锁定，不宣称原请求成功。</summary>
    internal void AcceptDifference(string key, TargetPreview observed)
    {
        session.Require(Role.Engineer);
        if (!gate.Wait(0)) throw new ProductionException("请等待当前操作完成。");
        try
        {
            var row = store.Find<TargetResult>(Collection.RecipeTargets, key);
            if (row is not { Atomic: false, Pending: true, Observation: not null } ||
                row.Observation != observed || row.Change.Preview.Target != observed.Target ||
                session.Now - row.Time > TimeSpan.FromMinutes(2) ||
                actions.Preview(row.Change.Field.ApplyAction, row.Change.Value) != observed)
                throw new ProductionException("实际值已变化，请重新核对。");
            Save([row], new(ApplyStatus.ReviewedDifference, $"原结果未知，人工核对当前值 {observed.Original}"));
        }
        finally { gate.Release(); }
    }

    /// <summary>每次阶段变更与审计记录一同提交。</summary>
    private void Save(TargetResult[] rows, ApplyResult result)
    {
        var log = session.Log(result.Status.ToString(), rows[0].Change.Station, rows[0].RequestId);
        store.Commit([log, .. rows.Select(x => Record(x with { Time = session.Now, Result = result }))]);
    }

    /// <summary>未决目标单独索引，便于从异常中断状态恢复。</summary>
    private static Change Record(TargetResult row) =>
        new(Collection.RecipeTargets, row.Key, row, row.Time, row.Pending ? "Pending" : "Finished");
}
