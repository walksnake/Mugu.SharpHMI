namespace Mugu.SharpHMI.Production;

/// <summary>下发各阶段单独保存，避免以协议成功推断已经切换工艺。</summary>
public enum ApplyStatus { NotSent, Sending, Rejected, Unknown, Acknowledged, Readback, Effective, ReviewedDifference }

/// <summary>保持目标、编码值和会话代次，供再次核对。</summary>
public sealed record TargetPreview(string Target, decimal Original, decimal Encoded, long Generation);

/// <summary>只以业务或协议的实际证据生成结果。</summary>
public sealed record ApplyResult(ApplyStatus Status, string Detail);

/// <summary>共享宿主既有点表与命令队列，注入预览、写和可选的设备提交能力。</summary>
public sealed record DeviceActions(Func<string, decimal, TargetPreview> Preview,
    Func<string, decimal, TargetPreview, Guid, CancellationToken, Task<ApplyResult>> WriteAsync,
    IDeviceCommit? Commit = null);

/// <summary>支持整体切换的设备插件必须能用原请求号核对提交结果。</summary>
public interface IDeviceCommit
{
    /// <summary>检查该站能否暂存整组字段并原子采纳。</summary>
    bool Supports(string station);

    /// <summary>暂存并读回校验，不直接修改运行区。</summary>
    Task<bool> StageAsync(Guid requestId, IReadOnlyList<Difference> fields, CancellationToken token);

    /// <summary>按请求号提交整站。</summary>
    Task CommitAsync(string station, Guid requestId, CancellationToken token);

    /// <summary>仅查询，断线后不能借此重复提交。</summary>
    Task<ApplyResult> QueryAsync(string station, Guid requestId, CancellationToken token);
}

/// <summary>按工程单位校验，编码只能由动作服务产生。</summary>
public sealed record RecipeField(string Id, string Label, string Unit, string ApplyAction,
    decimal Minimum, decimal Maximum, int DecimalPlaces, string? EnglishLabel = null);

/// <summary>需要整站切换时显式声明，未配置协议契约则拒绝。</summary>
public sealed record RecipeDefinition(string Id, int Revision, RecipeField[] Fields, bool AtomicPerStation = false);

/// <summary>不可变版本及可并发编辑的草稿均以独立快照保存。</summary>
public sealed record Recipe(string DefinitionId, int Revision, string Name, int Version,
    Dictionary<string, decimal> Values, string Author, DateTimeOffset Time, int Edit = 0);

/// <summary>显示原始值与工程值的差异。</summary>
public sealed record Difference(RecipeField Field, decimal Value, TargetPreview Preview)
{
    public string Station => Preview.Target.Split('.')[0];
}

/// <summary>预览只提供一次提交凭据，实际下发从服务内的原快照读取。</summary>
public sealed record RecipePreview(Guid Id, Recipe Recipe, string User, IReadOnlyList<Difference> Changes);

/// <summary>每一批下发保留原作者、版本、请求号及模式。</summary>
public sealed record Execution(Guid Id, string Definition, int Version, string Author, DateTimeOffset Time, bool Atomic);

/// <summary>子请求对应每个目标，整站切换时共享同一设备请求号。</summary>
public sealed record TargetResult(Guid ExecutionId, Guid RequestId, Difference Change,
    ApplyResult Result, DateTimeOffset Time, bool Atomic)
{
    public string Key => $"{ExecutionId:N}:{Change.Field.Id}";
    public bool Pending => Result.Status is ApplyStatus.Sending or ApplyStatus.Unknown;
    public TargetPreview? Observation { get; init; }
}
