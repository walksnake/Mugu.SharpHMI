using System.Buffers.Binary;
using S7.Net.Protocol;

namespace Mugu.SharpHMI.S7;

/// <summary>SDK 未公开逐帧引用号，按 RFC 1006 与 S7ANY 显式核对应答。</summary>
internal static class S7Frames
{
    /// <summary>申请 1024 字节 TPDU，后续请求只用协商的较小 PDU。</summary>
    internal static byte[] Connect(TsapPair pair) =>
        [3,0,0,22,17,0xe0,0,0,0,1,0,0xc1,2,pair.Local.FirstByte,pair.Local.SecondByte,
            0xc2,2,pair.Remote.FirstByte,pair.Remote.SecondByte,0xc0,1,10];

    /// <summary>固定单笔在途，按双方限制协商 480 字节以内的 PDU。</summary>
    internal static byte[] Setup(ushort id) => Job(id, [0xf0,0,0,1,0,1,1,0xe0], []);

    /// <summary>按字节读取连续区，位写以相对位号寻址。</summary>
    internal static byte[] Request(ushort id, S7Point point, int count, byte[]? write = null)
    {
        bool bit = write != null && point.Bit != null;
        var address = point.Start * 8 + (bit ? point.Bit!.Value : 0);
        byte[] parameters = [write == null ? (byte)4 : (byte)5,1,0x12,10,0x10,bit ? (byte)1 : (byte)2,
            (byte)(count >> 8),(byte)count,(byte)(point.Db >> 8),(byte)point.Db,(byte)point.Area,
            (byte)(address >> 16),(byte)(address >> 8),(byte)address];
        int bits = bit ? 1 : count * 8;
        return Job(id, parameters, write == null ? [] : [0,bit ? (byte)3 : (byte)4,(byte)(bits >> 8),(byte)bits,..write]);
    }

    /// <summary>长度分别计算 TPKT 与 S7 各段，二者的起点不同。</summary>
    private static byte[] Job(ushort id, byte[] parameters, byte[] data)
    {
        byte[] frame = [3,0,0,0,2,0xf0,0x80,0x32,1,0,0,(byte)(id >> 8),(byte)id,
            0,(byte)parameters.Length,0,(byte)data.Length,..parameters,..data];
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), checked((ushort)frame.Length));
        return frame;
    }

    /// <summary>核对引用号和分段长度，协议异常不证明写操作被拒绝。</summary>
    internal static void Check(byte[] pdu, ushort id, byte function)
    {
        if (pdu.Length < 12 || pdu[0] != 0x32 || pdu[1] != 3 || Word(pdu,4) != id ||
            Word(pdu,6) + Word(pdu,8) + 12 != pdu.Length)
            throw new IOException("S7 应答标识或长度无效");
        if (Word(pdu,10) != 0) throw new IOException($"S7 全局错误 {Word(pdu,10):X4}");
        int length = function == 0xf0 ? 8 : 2;
        if (Word(pdu,6) != length || pdu[12] != function || (length == 2 && pdu[13] != 1))
            throw new IOException("S7 功能或参数不匹配");
    }

    /// <summary>固定字段均为大端无符号整数。</summary>
    internal static ushort Word(byte[] bytes, int position) =>
        BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(position));
}
