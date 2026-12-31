using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Mugu.SharpHMI.Native;

/// <summary>同一段始终使用统一的地址单位，寄存器与原生位由不同命令处理。</summary>
internal sealed record NativeAddress(string Area, byte Code, long Start, long Max, bool Bits, int? Mask = null)
{
    public long FirstBit => Bits ? Start : Start * 16 + (Mask ?? 0);
}

/// <summary>冻结读写所需的值类型和排列。两个驱动独立编译这份代码，不要求同时安装。</summary>
internal sealed class NativePoint
{
    private readonly bool _little, _lowFirst;
    private readonly decimal? _min, _max;
    private readonly Encoding? _text;
    public string Id { get; }
    public NativeAddress Address { get; }
    public string Original { get; }
    public string Type { get; }
    public int Width { get; }
    public int BitCount => Address.Bits || Address.Mask.HasValue ? 1 : Width * 16;
    public bool Readable { get; }
    public bool Writable { get; }
    public string Target => $"{Address.Area}:{Address.FirstBit}:{BitCount}";

    /// <summary>数值多字序按点位覆盖设备，字符串按连续字节存储。</summary>
    public NativePoint(Tag tag, NativeAddress address, bool little, string wordOrder, bool canWriteMask = false)
    {
        (Id, Address, Type, Original) = (tag.Id, address, tag.Type, tag.Address);
        _little = little;
        (_min, _max) = (tag.Minimum, tag.Maximum);
        Readable = tag.Access != "WriteOnly";
        Writable = tag.Access != "ReadOnly";
        Width = Type switch
        {
            "Bool" or "Int16" or "UInt16" => 1,
            "Int32" or "UInt32" or "Float32" => 2,
            "Int64" or "UInt64" or "Float64" => 4,
            "String" => tag.WordCount,
            _ => throw new ArgumentException($"不支持类型 {Type}")
        };
        var order = new ProtocolOptions(tag.Options, "WordOrder").Get("WordOrder", wordOrder);
        if (order is not ("LowFirst" or "HighFirst" or "") || order == "" && Width > 1 && Type != "String")
            throw new ArgumentException("须用 WordOrder 明确指定 HighFirst 或 LowFirst。");
        _lowFirst = order == "LowFirst";
        Validate(tag, canWriteMask);
        if (Type == "String") _text = TextEncoding(tag.Encoding);
    }

    /// <summary>原生地址和 Modbus 点表互斥，禁止混写后由驱动静默忽略。</summary>
    private void Validate(Tag tag, bool canWriteMask)
    {
        if (tag.Area != "HoldingRegister" || tag.Offset != 0 || tag.Bit != null || tag.ByteOrder != null ||
            tag.WordOrder != null || tag.WriteMode != "Auto") throw new ArgumentException("原生地址与 Modbus 点位选项冲突。");
        if (string.IsNullOrWhiteSpace(Id) || tag.Access is not ("ReadOnly" or "ReadWrite" or "WriteOnly"))
            throw new ArgumentException("无效的点名或访问方式。");
        if (Width < 1 || Width > 960 || Address.Start < 0 || Address.Start + Width - 1 > Address.Max)
            throw new ArgumentException("地址或字段长度越界。");
        if ((Type == "Bool") != (Address.Bits || Address.Mask.HasValue))
            throw new ArgumentException("位地址和 Bool 类型必须匹配。");
        if (Address.Mask.HasValue && Writable && (!canWriteMask || !Readable))
            throw new ArgumentException("可写字内位需要独立位写能力及回读权限。");
        if (_min > _max || Type is "Bool" or "String" && (_min.HasValue || _max.HasValue))
            throw new ArgumentException("点位上下限无效。");
        if (Type != "String" && tag.WordCount != 0) throw new ArgumentException("仅文本类型使用 WordCount。");
    }

    /// <summary>严格检查文本有效性，避免无效批次号被替换成问号。</summary>
    private static Encoding TextEncoding(string name) => name.ToUpperInvariant() switch
    {
        "UTF-8" => new UTF8Encoding(false, true),
        "ASCII" => Encoding.GetEncoding(20127, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
        _ => throw new ArgumentException($"不支持的文本编码 {name}。")
    };

    /// <summary>沿用每帧采样时刻，单点编码异常只损失该点。</summary>
    public DriverSample Decode(Block block, NativeReply reply, long at)
    {
        if (reply.Code != 0) return new(Id, null, PointQuality.Bad, reply.Status, at);
        try
        {
            int index = checked((int)(Address.Start - block.Start));
            object value = Address.Bits ? reply.Data[index] != 0 : FromWords(reply.Data.AsSpan(index * 2, Width * 2));
            if (value is double d && !double.IsFinite(d) || value is float f && !float.IsFinite(f))
                return new(Id, null, PointQuality.Bad, "非有限浮点数", at);
            return new(Id, value, PointQuality.Good, reply.Status, at);
        }
        catch (DecoderFallbackException)
        {
            return new(Id, null, PointQuality.Bad, "文本编码无效", at);
        }
    }

    /// <summary>线序与字序分别转换，保证 64 位整数不会先提升成浮点数。</summary>
    private object FromWords(ReadOnlySpan<byte> bytes)
    {
        if (_text != null)
        {
            int end = bytes.IndexOf((byte)0);
            return _text.GetString(end < 0 ? bytes : bytes[..end]);
        }
        Span<byte> data = stackalloc byte[bytes.Length];
        bytes.CopyTo(data);
        Swap(data);
        if (Address.Mask is int bit) return (BinaryPrimitives.ReadUInt16BigEndian(data) & (1 << bit)) != 0;
        return Type switch
        {
            "UInt16" => (object)BinaryPrimitives.ReadUInt16BigEndian(data),
            "Int16" => BinaryPrimitives.ReadInt16BigEndian(data),
            "UInt32" => BinaryPrimitives.ReadUInt32BigEndian(data),
            "Int32" => BinaryPrimitives.ReadInt32BigEndian(data),
            "UInt64" => BinaryPrimitives.ReadUInt64BigEndian(data),
            "Int64" => BinaryPrimitives.ReadInt64BigEndian(data),
            "Float32" => BinaryPrimitives.ReadSingleBigEndian(data),
            "Float64" => BinaryPrimitives.ReadDoubleBigEndian(data),
            _ => throw new InvalidOperationException("未识别的数值类型。")
        };
    }

    /// <summary>所有范围、宽度和编码校验都在尝试发送之前完成。</summary>
    public byte[] Encode(Tag tag, object value)
    {
        if (!Writable || tag.Type != Type || tag.Address != Original || tag.Access is not ("ReadWrite" or "WriteOnly"))
            throw new ArgumentException($"点 {Id} 不可写或地址定义已变化。");
        if (Address.Bits || Address.Mask.HasValue)
            return value is bool state ? [(byte)(state ? 1 : 0)] : throw new ArgumentException("原生位需要布尔值。");
        byte[] data = new byte[Width * 2];
        if (_text != null)
        {
            if (value is not string text || text.Contains('\0') || _text.GetByteCount(text) > data.Length)
                throw new ArgumentException("文本内容或容量不符合点位定义。");
            _text.GetBytes(text, data);
            return data;
        }
        if (value == null || value is bool or string) throw new ArgumentException("要求类型化数值。");
        if (_min.HasValue || _max.HasValue)
        {
            var range = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            if (range < _min || range > _max) throw new ArgumentException("值超出点位范围。");
        }
        WriteNumber(value, data);
        Swap(data);
        return data;
    }

    /// <summary>整数禁止隐式舍入，浮点溢出禁止发往设备。</summary>
    private void WriteNumber(object value, Span<byte> data)
    {
        if (Type is "Float32" or "Float64")
        {
            double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (!double.IsFinite(d) || Type == "Float32" && !float.IsFinite((float)d))
                throw new ArgumentException("浮点值非法。");
            if (Type == "Float32") BinaryPrimitives.WriteSingleBigEndian(data, (float)d);
            else BinaryPrimitives.WriteDoubleBigEndian(data, d);
            return;
        }
        decimal n = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        if (decimal.Truncate(n) != n) throw new ArgumentException("整数不接受小数。");
        switch (Type)
        {
            case "UInt16": BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)n); break;
            case "Int16": BinaryPrimitives.WriteInt16BigEndian(data, (short)n); break;
            case "UInt32": BinaryPrimitives.WriteUInt32BigEndian(data, (uint)n); break;
            case "Int32": BinaryPrimitives.WriteInt32BigEndian(data, (int)n); break;
            case "UInt64": BinaryPrimitives.WriteUInt64BigEndian(data, (ulong)n); break;
            case "Int64": BinaryPrimitives.WriteInt64BigEndian(data, (long)n); break;
            default: throw new ArgumentException("不支持的数值类型。");
        }
    }

    /// <summary>两种翻转可独立组合，读写使用同一个逆变换。</summary>
    private void Swap(Span<byte> bytes)
    {
        if (_lowFirst) bytes.Reverse();
        if (_little == _lowFirst) return;
        for (int i = 0; i < bytes.Length; i += 2) (bytes[i], bytes[i + 1]) = (bytes[i + 1], bytes[i]);
    }
}
