using System.Buffers.Binary;

namespace Mugu.SharpHMI.Mitsubishi;

/// <summary>仅支持两种二进制帧，路由与设备规格互不推导。</summary>
internal sealed record McFrame(bool Four, bool Long, ushort Ticks, byte[] Route)
{
    public int HeaderSize => Four ? 13 : 9;

    /// <summary>写数据由调用者预编码，空负载仅代表读操作。</summary>
    public byte[] Request(ushort serial, byte code, bool bits, long offset, int count, ReadOnlySpan<byte> payload)
    {
        bool write = !payload.IsEmpty;
        int dataSize = (Long ? 14 : 12) + payload.Length;
        var frame = new byte[HeaderSize + dataSize];
        frame[0] = Four ? (byte)0x54 : (byte)0x50;
        if (Four) BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), serial);
        Route.CopyTo(frame, HeaderSize - 7);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(HeaderSize - 2), checked((ushort)dataSize));
        var body = frame.AsSpan(HeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(body, Ticks);
        body[2] = 1;
        body[3] = write ? (byte)0x14 : (byte)0x04;
        body[4] = (byte)((Long ? 2 : 0) + (bits ? 1 : 0));
        BinaryPrimitives.WriteUInt32LittleEndian(body[6..], checked((uint)offset));
        body[Long ? 10 : 9] = code;
        BinaryPrimitives.WriteUInt16LittleEndian(body[(Long ? 12 : 10)..], checked((ushort)count));
        payload.CopyTo(body[(Long ? 14 : 12)..]);
        return frame;
    }

    /// <summary>先验证固定头和设备可返回的长度上限，再按长度读取响应。</summary>
    public int Size(ReadOnlySpan<byte> header, ushort serial)
    {
        if (header.Length != HeaderSize || header[0] != (Four ? 0xd4 : 0xd0) || header[1] != 0 ||
            !header.Slice(HeaderSize - 7, 5).SequenceEqual(Route))
            throw new InvalidDataException("三菱响应子头或目标路由不匹配。");
        if (Four && (BinaryPrimitives.ReadUInt16LittleEndian(header[2..]) != serial || header[4] != 0 || header[5] != 0))
            throw new InvalidDataException("4E 序号或保留字段不匹配。");
        int size = BinaryPrimitives.ReadUInt16LittleEndian(header[^2..]);
        if (size is < 2 or > 1922) throw new InvalidDataException("三菱响应长度越界。");
        return size;
    }

    /// <summary>每点一个半字节，展开成每点一字节供通用逻辑处理。</summary>
    public static byte[] UnpackBits(ReadOnlySpan<byte> bytes, int count)
    {
        if (bytes.Length != (count + 1) / 2 || (count % 2 != 0 && (bytes[^1] & 15) != 0))
            throw new InvalidDataException("三菱位响应长度或末位填充无效。");
        byte[] values = new byte[count];
        for (int i = 0; i < count; i++)
        {
            byte raw = bytes[i / 2];
            values[i] = (byte)(i % 2 == 0 ? raw >> 4 : raw & 15);
            if (values[i] > 1) throw new InvalidDataException("三菱位值必须为 0 或 1。");
        }
        return values;
    }
}
