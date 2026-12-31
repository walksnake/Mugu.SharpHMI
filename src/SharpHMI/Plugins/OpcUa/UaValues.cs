using Opc.Ua;

namespace Mugu.SharpHMI.OpcUa;

/// <summary>绑定保留会话内的 NodeId 与单点权限，不将私有 SDK 对象交给页面。</summary>
internal sealed record UaBinding(UaPoint Point, NodeId? Node, byte Access = 0, string Error = "")
{
    internal bool CanRead => Error.Length == 0 && (Access & AccessLevels.CurrentRead) != 0;
    internal bool CanWrite => Error.Length == 0 && (Access & AccessLevels.CurrentWrite) != 0;
    internal DriverSample Unavailable => new(Point.Id, null, PointQuality.Bad,
        Error.Length == 0 ? "0x803A0000 BadNotReadable" : Error);
}

/// <summary>原生状态以十六进制保留，质量和时间分别传递。</summary>
internal static class UaValues
{
    /// <summary>缺失的时间不推断为当前值，客户端单调时间另行提供。</summary>
    private static DateTimeOffset? Time(DateTime time) =>
        time == DateTime.MinValue ? null : new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc));

    /// <summary>溢出和语义变化即使携带 Good 主状态也不能参与正常计算。</summary>
    internal static DriverSample Decode(UaPoint point, DataValue value, long at)
    {
        var status = value.StatusCode;
        var native = $"0x{status.Code:X8}";
        var quality = PointQuality.Good;
        object? result = null;
        if (StatusCode.IsBad(status)) quality = PointQuality.Bad;
        else if (StatusCode.IsUncertain(status) || status.Overflow || status.SemanticsChanged || status.StructureChanged)
            quality = PointQuality.Uncertain;
        else
        {
            result = point.Decode(value.Value);
            if (result == null)
            {
                quality = PointQuality.Bad;
                native += " 缺值或标量类型不匹配";
            }
        }
        return new DriverSample(point.Id, result, quality, native, at, Time(value.SourceTimestamp), Time(value.ServerTimestamp));
    }

    /// <summary>GoodCompletesAsynchronously 只证明中间系统已接收。</summary>
    internal static DriverWrite Result(StatusCode status)
    {
        var native = $"0x{status.Code:X8}";
        if (StatusCode.IsBad(status)) return new(DriverWriteState.Rejected, "UA 服务器拒绝写入", native);
        if (!StatusCode.IsGood(status)) return new(DriverWriteState.Unknown, "UA 写入质量不确定", native);
        return new(DriverWriteState.Acknowledged,
            status.CodeBits == StatusCodes.GoodCompletesAsynchronously ? "UA 异步受理，待设备反馈" : "UA 写入应答", native);
    }
}
