using Mugu.SharpHMI.Production;

/// <summary>只替换持久化边界，测试故障时业务服务的行为。</summary>
internal sealed class StoreStub(IProductionStore store) : IProductionStore
{
    public bool Fail { get; set; }
    public bool FailCompleted { get; set; }

    /// <summary>在提交完成记录前模拟断电。</summary>
    public void Commit(params Change[] changes)
    {
        if (Fail || (FailCompleted && changes.Any(x => x.Value is TargetResult { Result.Status: ApplyStatus.Readback })))
            throw new StorageException("磁盘故障", new System.IO.IOException());
        store.Commit(changes);
    }

    /// <summary>按键透传。</summary>
    public T? Find<T>(Collection table, string id) => store.Find<T>(table, id);

    /// <summary>分页透传。</summary>
    public IReadOnlyList<T> Page<T>(Collection table, int limit, int offset = 0, string? subject = null,
        DateTimeOffset? since = null) => store.Page<T>(table, limit, offset, subject, since);

    /// <summary>归档透传。</summary>
    public void TrimHistory(DateTimeOffset before, int maxRows) => store.TrimHistory(before, maxRows);

    /// <summary>浏览透传。</summary>
    public IReadOnlyList<DatabaseRow> Browse(Collection table, int limit, int offset) => store.Browse(table, limit, offset);

    /// <summary>释放存储句柄。</summary>
    public void Dispose() => store.Dispose();
}
