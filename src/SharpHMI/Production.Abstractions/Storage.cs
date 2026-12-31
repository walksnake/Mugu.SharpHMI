namespace Mugu.SharpHMI.Production;

/// <summary>由宿主指定存储提供者，XAML 加载时不操作磁盘。</summary>
public interface IStoreFactory
{
    /// <summary>仅在应用启动后打开数据库。</summary>
    IProductionStore Open();
}

/// <summary>限定持久化集合，避免把调用方查询文本作为数据库命令。</summary>
public enum Collection
{
    RecipeDefinitions, RecipeDrafts, RecipeVersions, RecipeExecutions, RecipeTargets,
    AlarmEvents, AlarmTransitions, OperationLogs, SampleHistory, Accounts
}

/// <summary>Expected 为 0 要求新建，大于 0 要求精确版本，空值只用于持有独占写权限的追加或覆盖。</summary>
public sealed record Change(Collection Table, string Id, object Value, DateTimeOffset Time,
    string Subject = "", long? Expected = null);

/// <summary>全部关联修改一次落盘，不跨 PLC 网络请求持有事务。</summary>
public interface IProductionStore : IDisposable
{
    /// <summary>保留调用方声明的实际值类型，按主键读取。</summary>
    T? Find<T>(Collection table, string id);

    /// <summary>按记录时间倒序分页，按主题或时间过滤。</summary>
    IReadOnlyList<T> Page<T>(Collection table, int limit, int offset = 0,
        string? subject = null, DateTimeOffset? since = null);

    /// <summary>提交不可分割的一组修改。</summary>
    void Commit(params Change[] changes);

    /// <summary>按天数和行数约束历史采样空间。</summary>
    void TrimHistory(DateTimeOffset before, int maxRows);

    /// <summary>只读查看允许展示的业务行，不暴露账户凭据。</summary>
    IReadOnlyList<DatabaseRow> Browse(Collection table, int limit, int offset);
}

/// <summary>只读浏览器的统一投影。</summary>
public sealed record DatabaseRow(DateTimeOffset Time, string Subject, string Key, string Data);

/// <summary>存储异常用于隔离不可恢复的磁盘故障与普通业务拒绝。</summary>
public sealed class StorageException(string message, Exception inner) : Exception(message, inner);

/// <summary>并发修改或无效参数必须重新预览，不能以新值覆盖。</summary>
public sealed class ProductionException(string message) : InvalidOperationException(message);
