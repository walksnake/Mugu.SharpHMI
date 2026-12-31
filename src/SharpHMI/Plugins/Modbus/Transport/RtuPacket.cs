using System.Buffers.Binary;

namespace Mugu.SharpHMI.Modbus.Transport;

/// <summary>RTU 原始字节帧用于串口和透明网关，两者只共享编解码逻辑。</summary>
internal static class RtuPacket
{
    private static readonly ushort[] Table = Enumerable.Range(0, 256).Select(Entry).ToArray();

    /// <summary>构造反射多项式查表项，减少轮询开销。</summary>
    private static ushort Entry(int value)
    {
        for (int i = 0; i < 8; i++)
            value = (value & 1) != 0 ? 0xa001 ^ (value >> 1) : value >> 1;
        return (ushort)value;
    }

    /// <summary>按 Modbus 规定使用 0xffff 初始值。</summary>
    internal static ushort Crc(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xffff;
        foreach (byte value in bytes) crc = (ushort)((crc >> 8) ^ Table[(crc ^ value) & 255]);
        return crc;
    }

    /// <summary>站号参与 CRC 计算，校验码低字节在先。</summary>
    internal static byte[] Request(byte unit, byte[] pdu)
    {
        byte[] result = [unit, .. pdu, 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(result.Length - 2), Crc(result.AsSpan(0, result.Length - 2)));
        return result;
    }

    /// <summary>读响应第三字节为数据长度，写响应固定八字节，异常响应固定五字节。</summary>
    internal static int Size(ReadOnlySpan<byte> prefix, byte unit, byte function)
    {
        if (prefix[0] != unit) throw new InvalidDataException("RTU 站号不匹配。");
        if (prefix[1] == (function | 0x80)) return 5;
        if (prefix[1] != function) throw new InvalidDataException("RTU 功能码不匹配。");
        if (function > 4) return 8;
        if (prefix[2] is < 1 or > 250) throw new InvalidDataException("RTU 响应长度无效。");
        return 5 + prefix[2];
    }

    /// <summary>完整校验后再交给协议层解析。</summary>
    internal static byte[] Payload(ReadOnlySpan<byte> bytes)
    {
        if (Crc(bytes) != 0) throw new InvalidDataException("RTU CRC 不匹配。");
        return bytes[1..^2].ToArray();
    }
}
