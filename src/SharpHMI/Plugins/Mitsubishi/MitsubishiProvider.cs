using System.Globalization;
using Mugu.SharpHMI.Native;

namespace Mugu.SharpHMI.Mitsubishi;

/// <summary>MC 和 SLMP 仅共享二进制 3E/4E 帧，禁止猜测端口、设备编号进制和机型。</summary>
public sealed class MitsubishiProvider(TimeProvider? time = null) : IDriverProvider
{
    /// <summary>只接受配置清单中已支持的两个入口。</summary>
    public bool Supports(string driver) => driver is "McTcp" or "SlmpTcp";
    public bool? UsesHostPort => true;

    /// <summary>先编译点表和路由，首次轮询时才打开 TCP。</summary>
    public IPointDriver Create(Device device)
    {
        if (!Supports(device.Driver) || string.IsNullOrWhiteSpace(device.Host) ||
            device.Port is < 1 or > 65535) throw new ArgumentException("三菱驱动必须配置有效的主机和专用端口。");
        var options = new ProtocolOptions(device.Options, "Frame", "DeviceSpec", "MonitorTicks", "Network",
            "Station", "ModuleIo", "ModuleStation", "MaxWords", "MaxBits", "WordOrder", "WordBitWrite", "WordBitBase");
        var frame = Compile(options, device.TimeoutMs);
        string order = options.Get("WordOrder", "LowFirst");
        if (order is not ("LowFirst" or "HighFirst")) throw new ArgumentException("WordOrder 无效。");
        var writer = McWordBitWriter.Create(options, frame.Long);
        var plan = new NativePlan(device, options.Number("MaxWords", 960, 1, 960), options.Number("MaxBits", 3584, 1, 3584),
            tag => new NativePoint(tag, Parse(tag, frame.Long), true, order, writer != null));
        foreach (var tag in device.Tags) writer?.Check(plan[tag.Id]);
        string key = $"MELSEC/{device.Host.ToLowerInvariant()}/{device.Port}/{Convert.ToHexString(frame.Route)}";
        return new NativeDriver(device, key, plan, new McWire(device.Host, device.Port, frame), time ?? TimeProvider.System, writer);
    }

    /// <summary>报文帧型与设备号长短规格独立选择。客户端超时应覆盖监视定时器。</summary>
    private static McFrame Compile(ProtocolOptions options, int timeout)
    {
        var frame = options.Get("Frame", "3E");
        var spec = options.Get("DeviceSpec", "QCompatible");
        if (frame is not ("3E" or "4E")) throw new ArgumentException("Frame 仅允许 3E 或 4E。");
        if (spec is not ("QCompatible" or "IqR")) throw new ArgumentException("DeviceSpec 仅允许 QCompatible 或 IqR。");
        int ticks = options.Number("MonitorTicks", 4, 1, 65535);
        if (timeout <= ticks * 250) throw new ArgumentException("TimeoutMs 必须超过 MonitorTicks × 250 毫秒。");
        int io = options.Number("ModuleIo", 0x3ff, 0, ushort.MaxValue);
        byte[] route = [(byte)options.Number("Network", 0, 0, 255), (byte)options.Number("Station", 255, 0, 255),
            (byte)io, (byte)(io >> 8), (byte)options.Number("ModuleStation", 0, 0, 255)];
        return new(frame == "4E", spec == "IqR", (ushort)ticks, route);
    }

    /// <summary>D 和 M 用十进制，X 和 Y 用十六进制。字内位保留索引供读写共用。</summary>
    private static NativeAddress Parse(Tag tag, bool extended)
    {
        var parts = tag.Address.ToUpperInvariant().Split('.');
        if (parts.Length > 2 || parts[0].Length < 2) throw new ArgumentException("三菱设备地址不完整。");
        var area = parts[0][..1];
        byte code = area switch
        {
            "D" => 0xa8, "M" => 0x90, "X" => 0x9c, "Y" => 0x9d, _ => throw new ArgumentException("仅支持 D、M、X、Y。")
        };
        if (area == "X" && tag.Access != "ReadOnly") throw new ArgumentException("输入区 X 只读。");
        var style = area is "X" or "Y" ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
        uint number = uint.Parse(parts[0].AsSpan(1), style, CultureInfo.InvariantCulture);
        int? mask = null;
        if (parts.Length == 2)
        {
            int bit = int.Parse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture);
            if (area != "D" || bit is < 0 or > 15) throw new ArgumentException("仅 D 字支持 .0 到 .15 的字内位。");
            mask = bit;
        }
        return new(area, code, number, extended ? uint.MaxValue : 0xffffff, area != "D", mask);
    }
}
