using S7.Net;
using S7.Net.Protocol;

namespace Mugu.SharpHMI.S7;

/// <summary>仅接入明确允许经典变量访问的控制器。</summary>
public sealed class S7Provider(TimeProvider? clock = null) : IDriverProvider
{
    /// <summary>不会自动降级或改用其他协议。</summary>
    public bool Supports(string driver) => driver == "S7Classic";
    public bool? UsesHostPort => true;

    /// <summary>禁止在设计器中连接或推测机架。</summary>
    public IPointDriver Create(Device device)
    {
        if (!Supports(device.Driver) || string.IsNullOrWhiteSpace(device.Host) || device.Port is < 1 or > 65535 || device.TimeoutMs<=0)
            throw new ArgumentException("S7 端点不完整");
        var options = new ProtocolOptions(device.Options, "Cpu", "Rack", "Slot", "LocalTsap", "RemoteTsap");
        var pair = Resolve(options);
        var points = device.Tags.Select(S7Point.Parse).ToDictionary(p => p.Tag.Id);
        if (points.Values.All(p => p.Tag.Access == "WriteOnly")) throw new ArgumentException("S7 需要至少一个可读点");
        return new S7Driver(device, pair, points, clock ?? TimeProvider.System);
    }

    /// <summary>自定义两端 TSAP 时不再套用 CPU 默认连接类别。</summary>
    private static TsapPair Resolve(ProtocolOptions options)
    {
        if (options.Get("LocalTsap", "") != "" || options.Get("RemoteTsap", "") != "")
        {
            if (options.Get("Rack", "") != "" || options.Get("Slot", "") != "" || options.Get("Cpu", "") != "")
                throw new ArgumentException("显式 TSAP 不能混用 CPU 或机架槽位");
            return new(Parse(options.Number("LocalTsap", -1, 0, 65535)), Parse(options.Number("RemoteTsap", -1, 0, 65535)));
        }
        var family = options.Required("Cpu");
        if (family is not ("S7300" or "S7400" or "S71200" or "S71500")) throw new ArgumentException("不支持的 S7 系列");
        return TsapPair.GetDefaultTsapPair(Enum.Parse<CpuType>(family),
            options.Number("Rack", -1, 0, 7), options.Number("Slot", -1, 0, 31));
    }

    /// <summary>点表中的目标选择器按网络字节序转换。</summary>
    private static Tsap Parse(int n) => new((byte)(n >> 8), (byte)n);
}
