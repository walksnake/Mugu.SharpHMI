using System.Buffers.Binary;

namespace Mugu.SharpHMI.Slave;

/// <summary>仿真器和协议线程共用一把锁，连续写时不能读到半组数据。</summary>
public sealed class SlaveTable<T>(Lock sync)
{
    private readonly T[] _values = new T[65536];

    public T this[int index]
    {
        get { lock (sync) return _values[index]; }
        set { lock (sync) _values[index] = value; }
    }
}

/// <summary>从站独立处理四个数据区，不调用待测客户端的规划或编码逻辑。</summary>
public sealed class SlaveMemory
{
    private readonly Lock _sync = new();

    /// <summary>创建独立寄存器表，供仿真界面写入输入量或读取输出量。</summary>
    public SlaveMemory()
    {
        Coils = new(_sync);
        Discretes = new(_sync);
        Holdings = new(_sync);
        Inputs = new(_sync);
    }

    public SlaveTable<bool> Coils { get; }
    public SlaveTable<bool> Discretes { get; }
    public SlaveTable<ushort> Holdings { get; }
    public SlaveTable<ushort> Inputs { get; }

    /// <summary>先判定整个请求有效，再对表进行一次性读写。</summary>
    internal byte[] Execute(byte[] pdu)
    {
        byte code = pdu[0];
        if (pdu.Length < 5) return Error(code, 3);
        int start = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1));
        ushort arg = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3));
        lock (_sync)
        {
            if (pdu.Length != 5 && code is >= 1 and <= 6) return Error(code, 3);
            if (code is 5 or 6) return Single(pdu, start, arg);
            if (code is not (1 or 2 or 3 or 4 or 15 or 16)) return Error(code, 1);
            if (start + arg > 65536) return Error(code, 2);
            int max = code switch { 1 or 2 => 2000, 15 => 1968, 16 => 123, _ => 125 };
            if (arg < 1 || arg > max) return Error(code, 3);
            return code <= 4 ? Read(code, start, arg) : Multiple(pdu, start, arg);
        }
    }

    /// <summary>标准异常响应保留原始功能码。</summary>
    internal static byte[] Error(byte code, byte reason) => [(byte)(code | 0x80), reason];

    /// <summary>连续位从响应首个字节最低位开始排列。</summary>
    private byte[] Read(byte code, int start, int count)
    {
        int bytes = code < 3 ? (count + 7) / 8 : count * 2;
        byte[] result = new byte[2 + bytes];
        result[0] = code;
        result[1] = (byte)bytes;
        for (int i = 0; i < count; i++)
        {
            if (code > 2)
            {
                ushort value = (code == 3 ? Holdings : Inputs)[start + i];
                BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(2 + i * 2), value);
            }
            else if ((code == 1 ? Coils : Discretes)[start + i])
                result[2 + i / 8] |= (byte)(1 << (i % 8));
        }
        return result;
    }

    /// <summary>单写成功必须回显原请求，非法线圈值不能改动表。</summary>
    private byte[] Single(byte[] pdu, int start, ushort value)
    {
        if (pdu[0] == 6) Holdings[start] = value;
        else if (value is 0 or 0xff00) Coils[start] = value != 0;
        else return Error(5, 3);
        return pdu;
    }

    /// <summary>批量写先验证数量和数据长度，成功仅回显起点和数量。</summary>
    private byte[] Multiple(byte[] pdu, int start, int count)
    {
        int bytes = pdu[0] == 15 ? (count + 7) / 8 : count * 2;
        if (pdu.Length != 6 + bytes || pdu[5] != bytes) return Error(pdu[0], 3);
        for (int i = 0; i < count; i++)
        {
            if (pdu[0] == 15)
                Coils[start + i] = (pdu[6 + i / 8] & (1 << (i % 8))) != 0;
            else
                Holdings[start + i] = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(6 + 2 * i));
        }
        return pdu[..5];
    }
}
