using System.Buffers.Binary;

namespace Mugu.SharpHMI.Slave;

/// <summary>用一次性故障注入复验断线、部分响应和串站保护。</summary>
public enum SlaveFault
{
    None, WrongUnit, WrongTransaction, WrongProtocol, WrongLength, WrongEcho, WrongCrc,
    WrongFunction, WrongByteCount, RejectAddress, Disconnect, Split, Drop
}

/// <summary>独立从站按请求帧读取长度，客户端不参与预期值生成。</summary>
internal sealed record SlaveFrames(byte Unit, byte[] Data, byte[] Header)
{
    /// <summary>保持一个请求一个响应，捕获分包或粘包时也能正确定位。</summary>
    public static async Task<SlaveFrames> ReceiveAsync(Stream stream, bool rtu, CancellationToken token)
    {
        byte[] prefix = new byte[7];
        await stream.ReadExactlyAsync(prefix, token);
        if (rtu) return await ReceiveRtuAsync(stream, prefix, token);
        int size = BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(4)) - 1;
        if (size is < 1 or > 253 || prefix[2] != 0 || prefix[3] != 0)
            throw new InvalidDataException("模拟从站收到无效 MBAP。");
        byte[] data = new byte[size];
        await stream.ReadExactlyAsync(data, token);
        return new(prefix[6], data, prefix);
    }

    /// <summary>RTU 请求最短八字节，批量写按第七字节声明的负载长度补齐。</summary>
    private static async Task<SlaveFrames> ReceiveRtuAsync(Stream stream, byte[] prefix, CancellationToken token)
    {
        int size = prefix[1] is 15 or 16 ? 9 + prefix[6] : 8;
        if (size > 256) throw new InvalidDataException("RTU 请求超长。");
        byte[] bytes = new byte[size];
        prefix.CopyTo(bytes, 0);
        await stream.ReadExactlyAsync(bytes.AsMemory(prefix.Length), token);
        if (Checksum(bytes) != 0) throw new InvalidDataException("RTU 请求 CRC 错误。");
        return new(bytes[0], bytes[1..^2], []);
    }

    /// <summary>仅对响应注入故障，便于区分从站执行状态和客户端收到的回执。</summary>
    public byte[] Reply(byte[] data, SlaveFault fault)
    {
        if (fault == SlaveFault.WrongEcho) data[^1] ^= 1;
        if (fault == SlaveFault.WrongFunction) data[0] ^= 1;
        if (fault == SlaveFault.WrongByteCount) data[1]++;
        byte unit = fault == SlaveFault.WrongUnit ? (byte)(Unit + 1) : Unit;
        if (Header.Length == 0) return RtuReply(data, unit, fault);
        if (fault == SlaveFault.WrongProtocol) Header[3]++;
        if (fault == SlaveFault.WrongTransaction) Header[1]++;
        ushort length = fault == SlaveFault.WrongLength ? (ushort)255 : (ushort)(1 + data.Length);
        BinaryPrimitives.WriteUInt16BigEndian(Header.AsSpan(4), length);
        Header[6] = unit;
        return [.. Header, .. data];
    }

    /// <summary>RTU 透传帧不用网络协议头，附加低字节在前的校验码。</summary>
    private static byte[] RtuReply(byte[] data, byte unit, SlaveFault fault)
    {
        byte[] bytes = [unit, .. data, 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(bytes.Length - 2), Checksum(bytes.AsSpan(0, bytes.Length - 2)));
        if (fault == SlaveFault.WrongCrc) bytes[^1] ^= 1;
        return bytes;
    }

    /// <summary>独立按位移位计算校验，覆盖末尾两个字节时余数应为零。</summary>
    private static ushort Checksum(ReadOnlySpan<byte> bytes)
    {
        int value = 65535;
        foreach (byte b in bytes)
        {
            value ^= b;
            for (int i = 0; i < 8; i++)
                value = (value & 1) == 1 ? (value >> 1) ^ 40961 : value >> 1;
        }
        return (ushort)value;
    }
}
