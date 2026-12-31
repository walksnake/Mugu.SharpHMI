using System.Buffers.Binary;
using Mugu.SharpHMI.Native;

namespace Mugu.SharpHMI.Fins;

/// <summary>FINS/UDP 单个数据报内同时带有站间路由、SID 和内存区命令。</summary>
internal sealed record FinsFrame(byte[] Destination, byte[] Source, byte Gct)
{
    /// <summary>地址与数量字段固定用大端，位访问的逻辑偏移换算成字编号及位号。</summary>
    public byte[] Request(byte sid, Block block, byte[]? data)
    {
        var request = new byte[18 + (data?.Length ?? 0)];
        request[0] = 0x80;
        request[2] = Gct;
        Destination.CopyTo(request, 3);
        Source.CopyTo(request, 6);
        request[9] = sid;
        request[10] = 1;
        request[11] = data == null ? (byte)1 : (byte)2;
        request[12] = block.Code;
        long word = block.Bits ? block.Start / 16 : block.Start;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(13), checked((ushort)word));
        request[15] = block.Bits ? (byte)(block.Start % 16) : (byte)0;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(16), checked((ushort)block.Count));
        data?.CopyTo(request, 18);
        return request;
    }

    /// <summary>转发时 GCT 可改变，其余返回地址、方向和命令必须严格匹配。</summary>
    public bool Matches(ReadOnlySpan<byte> response, byte sid, bool writing)
        => response.Length >= 14 && response[0] == 0xc0 && response[1] == 0 &&
           response.Slice(3, 3).SequenceEqual(Source) && response.Slice(6, 3).SequenceEqual(Destination) &&
           response[9] == sid && response[10] == 1 && response[11] == (writing ? 2 : 1);

    /// <summary>只有零状态允许取数据，附带状态标记的写入保持未知。</summary>
    public static NativeReply Decode(ReadOnlySpan<byte> response, Block block, bool writing)
    {
        ushort status = BinaryPrimitives.ReadUInt16BigEndian(response[12..]);
        if (status != 0) return new([], status, status is 0x1001 or 0x1002 or 0x1101 or 0x1103 or 0x110c or 0x2101);
        int expected = writing ? 0 : block.Count * (block.Bits ? 1 : 2);
        if (response.Length != 14 + expected) throw new InvalidDataException("FINS 成功应答长度与请求不符。");
        if (block.Bits && response[14..].IndexOfAnyExcept((byte)0, (byte)1) != -1)
            throw new InvalidDataException("FINS 位数据必须为 0 或 1。");
        return new(response[14..].ToArray());
    }
}
