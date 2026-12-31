using System.Buffers.Binary;
using System.Globalization;

namespace Mugu.SharpHMI.Modbus;

/// <summary>扩展寄存器数据类型时，只需提供标准高字高字节在前的编解码逻辑。</summary>
public interface IModbusValueCodec
{
    /// <summary>不支持的类型返回零，类型唯一性由配置阶段检查。</summary>
    int Words(string type);
    /// <summary>解码一段完整数据，不包含帧头。</summary>
    object Decode(string type, ReadOnlySpan<byte> bytes);
    /// <summary>编码一个工程原值，不拆分多字数值。</summary>
    void Encode(string type, object value, Span<byte> bytes);
}

/// <summary>有符号数和浮点数直接按二进制表示进行转换。</summary>
public sealed class ModbusValueCodec : IModbusValueCodec
{
    /// <summary>固定宽度用于启动时检查地址边界。</summary>
    public int Words(string type) => type switch
    {
        "Int16" or "UInt16" => 1,
        "Int32" or "UInt32" or "Float32" => 2,
        "Int64" or "UInt64" or "Float64" => 4,
        _ => 0
    };

    /// <summary>保持原始数值类型，不把 64 位整数经由浮点中转。</summary>
    public object Decode(string type, ReadOnlySpan<byte> bytes) => type switch
    {
        // 用 object 限定 switch 的公共结果类型，避免整数和单精度先被提升为 double。
        "Int16" => (object)BinaryPrimitives.ReadInt16BigEndian(bytes),
        "UInt16" => BinaryPrimitives.ReadUInt16BigEndian(bytes),
        "Int32" => BinaryPrimitives.ReadInt32BigEndian(bytes),
        "UInt32" => BinaryPrimitives.ReadUInt32BigEndian(bytes),
        "Int64" => BinaryPrimitives.ReadInt64BigEndian(bytes),
        "UInt64" => BinaryPrimitives.ReadUInt64BigEndian(bytes),
        "Float32" => BinaryPrimitives.ReadSingleBigEndian(bytes),
        "Float64" => BinaryPrimitives.ReadDoubleBigEndian(bytes),
        _ => throw new DriverRejectedException($"未知寄存器类型 {type}。")
    };

    /// <summary>整数不允许隐式四舍五入，浮点只接受可表示的有限值。</summary>
    public void Encode(string type, object value, Span<byte> bytes)
    {
        if (type is "Float32" or "Float64")
        {
            double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (!double.IsFinite(number) || type == "Float32" && !float.IsFinite((float)number))
                throw new DriverRejectedException("浮点值超出可表示范围。");
            if (type == "Float32") BinaryPrimitives.WriteSingleBigEndian(bytes, (float)number);
            else BinaryPrimitives.WriteDoubleBigEndian(bytes, number);
            return;
        }
        decimal integer = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        if (integer != decimal.Truncate(integer)) throw new DriverRejectedException("整数寄存器不接受小数。");
        switch (type)
        {
            case "Int16": BinaryPrimitives.WriteInt16BigEndian(bytes, (short)integer); break;
            case "UInt16": BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)integer); break;
            case "Int32": BinaryPrimitives.WriteInt32BigEndian(bytes, (int)integer); break;
            case "UInt32": BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)integer); break;
            case "Int64": BinaryPrimitives.WriteInt64BigEndian(bytes, (long)integer); break;
            case "UInt64": BinaryPrimitives.WriteUInt64BigEndian(bytes, (ulong)integer); break;
            default: throw new DriverRejectedException($"未知寄存器类型 {type}。");
        }
    }

    /// <summary>字序和字内字节序互不影响，编码解码复用同一逆变换。</summary>
    internal static void Reorder(Span<byte> bytes, bool lowWord, bool little)
    {
        if (lowWord) bytes.Reverse();
        if (lowWord == little) return;
        for (int i = 0; i < bytes.Length; i += 2)
            (bytes[i], bytes[i + 1]) = (bytes[i + 1], bytes[i]);
    }
}
