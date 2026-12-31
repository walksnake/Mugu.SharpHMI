namespace Mugu.SharpHMI;

/// <summary>时间限制作用于全部底层来源，避免多级计算掩盖采样差异。</summary>
public class ComputedTag
{
    public string Id { get; set; } = "";
    public string Function { get; set; } = "";
    public string Args { get; set; } = "";
    public string Type { get; set; } = "Decimal";
    public int MaxAgeMs { get; set; } = 3000;
    public int MaxSkewMs { get; set; } = int.MaxValue;
}

/// <summary>输入与实际写入类型分开，支持在确认前进行工程量换算。</summary>
public class PointAction
{
    public ActionRule? Rule { get; set; }
    public string Id { get; set; } = "";
    public string Target { get; set; } = "";
    public string Operation { get; set; } = "Write";
    public string InputType { get; set; } = "Decimal";
    public string Function { get; set; } = "";
    public string Args { get; set; } = "$input";
    public bool Confirm { get; set; } = true;
}

/// <summary>只传值，不向计算插件暴露设备客户端。</summary>
public interface IPointFunction
{
    string Id { get; }
    int Arity { get; }
    /// <summary>结果须可转换为声明类型，异常转换为无效质量。</summary>
    object Evaluate(IReadOnlyList<object> arguments);
}

/// <summary>扩展操作只能产生候选值。写入目标和权限由服务控制。</summary>
public interface IPointOperation
{
    string Id { get; }
    /// <summary>依据输入返回待校验的结果。</summary>
    object CreateCandidate(object input);
}

/// <summary>采样保留最后值。版本仅在值、代次或质量发生变化时递增。</summary>
public sealed record Sample(object? Value = null, string Error = "尚未采样", long Oldest = 0, long Newest = 0,
    long Version = 0, long Generation = 0, DateTimeOffset Time = default)
{
    public bool IsGood => Error.Length == 0;
    public object? ValidValue => IsGood && Quality == PointQuality.Good && !HasGap ? Value : null;
    public PointQuality Quality { get; init; } = Error.Length == 0 ? PointQuality.Good : PointQuality.Bad;
    public string NativeStatus { get; init; } = "";
    public bool HasGap { get; init; }
    public DateTimeOffset? SourceUtc { get; init; }
    public DateTimeOffset? ServerUtc { get; init; }
}

/// <summary>会话身份在预览和发送两次核对，审计策略由应用提供。</summary>
public interface IWritePolicy
{
    string Operator { get; }
    /// <summary>根据登录状态、目标和动作决定是否放行。</summary>
    bool Authorize(string target, string action);
    /// <summary>持久化提供者可在重启时恢复上次未决操作。</summary>
    bool RequiresReview(string target) => false;
    /// <summary>发送前失败需阻止请求，发送后失败不可变更设备事实。</summary>
    void Record(Guid requestId, string target, string status);
}
