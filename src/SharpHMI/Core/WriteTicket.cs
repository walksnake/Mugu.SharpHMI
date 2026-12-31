namespace Mugu.SharpHMI;

/// <summary>预览凭据由引擎创建，绑定原始目标及依赖版本，只允许提交一次。</summary>
public sealed class WriteTicket
{
    internal TicketData Data { get; }
    internal int Used;
    internal int Released;
    public Guid Id { get; }
    public string Action => Data.Action.Id;
    public string Target => Data.Action.Target;
    public object Value { get; }
    public object? Original { get; }
    public long Generation => Data.Generation;
    public bool Confirm => Data.Action.Confirm;

    /// <summary>界面只读取预览字段，不能自行构造请求。</summary>
    internal WriteTicket(TicketData data, object? original, object value, Guid id)
        => (Data, Original, Value, Id) = (data, original, value, id);

    /// <summary>内部保留初始身份和快照指纹，避免在确认期间替换参数。</summary>
    internal sealed record TicketData(HmiEngine Engine, PointAction Action, string User, long Time, long Generation,
        Dictionary<string, long> Versions, object Input, long Revision, long Identity);
}

/// <summary>应答、回读和不确定状态分开，设备实际生效由业务契约判断。</summary>
public enum WriteState { NotSent, Rejected, Unknown, Acknowledged, Readback }

/// <summary>持久化时请按操作 ID 关联审计和回执。</summary>
public sealed record WriteReceipt(Guid Id, string Target, WriteState State, string Detail)
{
    public string Driver { get; init; } = "";
    public string NativeStatus { get; init; } = "";
    public TimeSpan Elapsed { get; init; }
    public long Generation { get; init; }
    public PointQuality Quality { get; init; }
}
