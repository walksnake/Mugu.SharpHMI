using System.Buffers.Binary;

namespace Mugu.SharpHMI.Modbus;

/// <summary>保留从站明确拒绝请求时的原始诊断，允许同一连接继续轮询。</summary>
public sealed class ModbusRejectedException(byte function, byte code)
    : DriverRejectedException($"Modbus FC{function:D2} 被拒绝，异常码 0x{code:X2}。")
{
    public byte Function { get; } = function;
    public byte Code { get; } = code;
}

/// <summary>PDU 的地址和数量固定使用网络字节序，不受点位字节序影响。</summary>
public static class ModbusPdu
{
    /// <summary>限制每帧读取量，避免地址越界或超出 Modbus 最大帧。</summary>
    public static byte[] Read(byte function, int offset, int quantity)
    {
        if (function is < 1 or > 4) throw new DriverRejectedException("无效读功能码。");
        ValidateRange(offset, quantity, function <= 2 ? 2000 : 125);
        return Header(function, offset, quantity);
    }

    /// <summary>位数组采用低位优先，单线圈单独转换成 FC05 的标准编码。</summary>
    public static byte[] Write(byte function, int offset, int quantity, ReadOnlySpan<byte> values)
    {
        int maximum = function switch
        {
            5 or 6 => 1, 15 => 1968, 16 => 123, _ => throw new DriverRejectedException("无效写功能码。")
        };
        ValidateRange(offset, quantity, maximum);
        int size = ByteCount(function, quantity);
        if (values.Length != size) throw new DriverRejectedException("写入字节数与数量不匹配。");
        if (function is 5 or 15 && quantity % 8 != 0 && values[^1] >> (quantity % 8) != 0)
            throw new DriverRejectedException("线圈数据末尾填充位必须为零。");
        if (function == 5) return Header(function, offset, values[0] == 1 ? 0xff00 : 0);
        if (function == 6) return Header(function, offset, BinaryPrimitives.ReadUInt16BigEndian(values));
        return [.. Header(function, offset, quantity), (byte)size, .. values];
    }

    /// <summary>只有可信的应答才发布数据。设备可能已执行的异常保留为未知结果。</summary>
    public static void Verify(ReadOnlySpan<byte> request, ReadOnlySpan<byte> reply)
    {
        if (request.Length < 5 || reply.Length < 2) throw new InvalidDataException("请求或应答不完整。");
        byte function = request[0];
        if (reply.Length == 2 && reply[0] == (function | 0x80))
        {
            if (function > 4 && reply[1] is not (1 or 2 or 3 or 6 or 10))
                throw new IOException($"Modbus FC{function:D2} 异常码 0x{reply[1]:X2}，需核对写入结果。");
            throw new ModbusRejectedException(function, reply[1]);
        }
        if (function != reply[0]) throw new InvalidDataException("Modbus 应答功能码错误。");
        if (function > 4)
        {
            if (!request[..5].SequenceEqual(reply)) throw new InvalidDataException("Modbus 写回显不匹配。");
            return;
        }
        int size = ByteCount(function, BinaryPrimitives.ReadUInt16BigEndian(request[3..]));
        if (reply.Length != size + 2 || reply[1] != size) throw new InvalidDataException("Modbus 应答数据量错误。");
    }

    /// <summary>按线圈位数或寄存器字数推导数据长度。</summary>
    internal static int ByteCount(byte function, int quantity)
        => function is 1 or 2 or 5 or 15 ? (quantity + 7) / 8 : quantity * 2;

    /// <summary>先限制数量，再做减法，配置中的极大整数不会引发加法溢出。</summary>
    internal static void ValidateRange(int offset, int count, int maximum)
    {
        if (count < 1 || count > maximum || offset < 0 || offset > 65536 - count)
            throw new DriverRejectedException($"Modbus 起点 {offset}、数量 {count} 超出地址范围或每帧上限 {maximum}。");
    }

    /// <summary>读、写功能的前五字节按统一方式编码。</summary>
    private static byte[] Header(byte code, int offset, int argument)
        => [code, (byte)(offset >> 8), (byte)offset, (byte)(argument >> 8), (byte)argument];
}
