using static System.Buffers.Binary.BinaryPrimitives;

namespace Mugu.SharpHMI.TwinCatAds;

/// <summary>仅在值边界进行小端转换，严格保持 CLR 值类型。</summary>
internal static class AdsValues
{
    /// <summary>非法布尔、非有限浮点和不完整文本都不能成为正常样本。</summary>
    public static object Decode(AdsField field, ReadOnlySpan<byte> data)
    {
        if (data.Length != field.Size) throw new InvalidDataException("ADS 载荷长度不符。");
        return field.Type switch
        {
            "Bool" when data[0] <= 1 => (object)(data[0] == 1),
            "Int16" => ReadInt16LittleEndian(data), "UInt16" => ReadUInt16LittleEndian(data),
            "Int32" => ReadInt32LittleEndian(data), "UInt32" => ReadUInt32LittleEndian(data),
            "Int64" => ReadInt64LittleEndian(data), "UInt64" => ReadUInt64LittleEndian(data),
            "Float32" when ReadSingleLittleEndian(data) is var f && float.IsFinite(f) => f,
            "Float64" when ReadDoubleLittleEndian(data) is var d && double.IsFinite(d) => d,
            "String" => DecodeText(field, data),
            _ => throw new InvalidDataException("ADS 标量无效。")
        };
    }

    /// <summary>宽字符按完整 UTF-16 码元寻找终止符。</summary>
    private static string DecodeText(AdsField field, ReadOnlySpan<byte> data)
    {
        int width = field.TypeId == 31 ? 2 : 1;
        for (int i = 0; i < data.Length; i += width)
            if (data[i] == 0 && (width == 1 || data[i + 1] == 0)) return field.TextEncoding!.GetString(data[..i]);
        throw new InvalidDataException("ADS 字符串缺少结束符。");
    }

    /// <summary>拒绝隐式截断和意外类型转换，写入参数必须与冻结点表相符。</summary>
    public static byte[] Encode(AdsField field, object value)
    {
        if (field.Minimum.HasValue || field.Maximum.HasValue)
        {
            decimal n = Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
            if (n < field.Minimum || n > field.Maximum) throw new ArgumentOutOfRangeException(field.Id);
        }
        var bytes = new byte[field.Size];
        switch (field.Type, value)
        {
            case ("Bool", bool flag): bytes[0] = (byte)(flag ? 1 : 0); break;
            case ("Int16", short i): WriteInt16LittleEndian(bytes, i); break;
            case ("UInt16", ushort i): WriteUInt16LittleEndian(bytes, i); break;
            case ("Int32", int i): WriteInt32LittleEndian(bytes, i); break;
            case ("UInt32", uint i): WriteUInt32LittleEndian(bytes, i); break;
            case ("Int64", long i): WriteInt64LittleEndian(bytes, i); break;
            case ("UInt64", ulong i): WriteUInt64LittleEndian(bytes, i); break;
            case ("Float32", float f) when float.IsFinite(f): WriteSingleLittleEndian(bytes, f); break;
            case ("Float64", double f) when double.IsFinite(f): WriteDoubleLittleEndian(bytes, f); break;
            default: throw new ArgumentException($"ADS 写入需要 {field.Type}。");
        }
        return bytes;
    }
}
