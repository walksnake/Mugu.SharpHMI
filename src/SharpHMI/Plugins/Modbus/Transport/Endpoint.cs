using System.IO.Ports;

namespace Mugu.SharpHMI.Modbus.Transport;

/// <summary>统一物理端点标识，同一串口的通信参数不能由多个站重复切换。</summary>
internal sealed record Endpoint(string Mode, string Host, int Port, int Baud, int Data, Parity Parity, StopBits Stop)
{
    public string Key => Mode + "|" + Host + "|" + Port;

    /// <summary>串行地址必须是单播，TCP 直连设备的单元标识按其手册确定。</summary>
    public static Endpoint From(Device device)
    {
        if (device.Driver != "ModbusTcp" && device.UnitId is 0 or > 247)
            throw new DriverRejectedException("RTU 站号必须为 1 至 247。");
        if (device.Driver != "ModbusRtu")
        {
            if (string.IsNullOrWhiteSpace(device.Host) || device.Port is < 1 or > 65535)
                throw new DriverRejectedException("Modbus TCP 主机或端口无效。");
            return new(device.Driver, device.Host.ToLowerInvariant(), device.Port, 0, 0, Parity.None, StopBits.None);
        }
        if (string.IsNullOrWhiteSpace(device.PortName) || device.BaudRate <= 0 || device.DataBits != 8 ||
            !Enum.TryParse<Parity>(device.Parity, true, out var parity) || !Enum.IsDefined(parity) ||
            device.StopBits is not (1 or 2))
            throw new DriverRejectedException("RTU 要求有效串口、波特率、八位数据位、校验方式和一或两位停止位。");
        var port = OperatingSystem.IsWindows() ? device.PortName.ToUpperInvariant() : device.PortName;
        return new(device.Driver, port, 0, device.BaudRate, device.DataBits, parity, (StopBits)device.StopBits);
    }

    /// <summary>高速串口按固定时间，其余按实际字符长度计算。保守向上取整为毫秒。</summary>
    internal int CharacterGap(bool betweenFrames)
    {
        if (Baud > 19200) return betweenFrames ? 2 : 1;
        int bits = 1 + Data + (Parity == Parity.None ? 0 : 1) + (int)Stop;
        return (int)Math.Ceiling((betweenFrames ? 3500d : 1500d) * bits / Baud);
    }
}
