namespace Mugu.SharpHMI.Production;

/// <summary>身份权限按实际会话判断，避免绕过界面直接写入。</summary>
public enum Role { Viewer, Operator, Engineer, Administrator }

/// <summary>公开身份不携带校验凭据。</summary>
public sealed record User(string Name, Role Role, bool Enabled = true);

/// <summary>宿主可接入自己的身份来源，未提供时启用本地账户。</summary>
public interface IUserDirectory
{
    /// <summary>校验身份并取得最新权限。</summary>
    User? Authenticate(string name, string password);
    /// <summary>复核账户是否仍有效。</summary>
    User? Resolve(string name);
    /// <summary>只返回公开信息。</summary>
    IReadOnlyList<User> List();
    /// <summary>保存账户和角色，空密码保留现有凭据。</summary>
    void Save(User user, string? password);
}

/// <summary>按 UTC 归档操作，保留可跨系统核对的操作号。</summary>
public sealed record OperationLog(Guid Id, string Actor, string Action, string Detail, DateTimeOffset Time);

/// <summary>空值即质量无效，应在曲线中保留断点。</summary>
public sealed record Sample(DateTimeOffset Time, string Point, decimal? Value);

/// <summary>将告警来源与显示文字分离，历史消息随语言切换。</summary>
public sealed record AlarmRule(string Id, string Device, string Point, string MessageKey,
    string? HighPoint = null, decimal High = 1, int OnDelayMs = 0, int OffDelayMs = 0)
{
    public string Group { get; init; } = "Default";
    public string Severity { get; init; } = "High";
    public int Revision { get; init; } = 1;
    public decimal Deadband { get; init; }
    public bool RequireAck { get; init; } = true;
    public bool Connection { get; init; }
    public decimal? FaultCode { get; init; }
}

/// <summary>每次超限单独编号，条件恢复、质量和人员确认相互独立。</summary>
public sealed record AlarmEvent(Guid Id, AlarmRule Rule, DateTimeOffset Time, decimal Value, decimal Limit)
{
    public bool Unknown { get; init; }
    public int Sequence { get; init; } = 1;
    public DateTimeOffset? Recovered { get; init; }
    public DateTimeOffset? Acknowledged { get; init; }
    public string? Operator { get; init; }
    public bool Active => !Recovered.HasValue;
    public bool Open => Active || (Rule.RequireAck && !Acknowledged.HasValue);
}

/// <summary>故障原因和可执行提示均由项目定义。</summary>
public sealed record Fault(string Code, string Message, string Remedy, string? EnglishMessage = null, string? EnglishRemedy = null);

/// <summary>示例与真实站可以设置不同的归档及采集策略。</summary>
public sealed class ProductionOptions
{
    /// <summary>关闭时仅在内存评估告警，跳过告警恢复加载和采样归档，账户和操作审计仍持久化。</summary>
    public bool PersistTelemetry { get; init; } = true;
    public string? ExportDirectory { get; init; }
    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Retention { get; init; } = TimeSpan.FromDays(30);
    public int MaxSamples { get; init; } = 500000;
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    public IUserDirectory? Users { get; init; }
    public Action<Exception>? OnError { get; init; }
}
