using System.Globalization;

namespace Mugu.SharpHMI.Modbus;

/// <summary>从点表复制出只读描述，运行期间配置变化不能悄悄改写目标地址。</summary>
internal sealed class ModbusPoint
{
    private readonly IModbusValueCodec? _codec;
    private readonly bool _little, _lowWord;
    private readonly int? _bit;
    private readonly decimal? _minimum, _maximum;

    /// <summary>先区分位区和寄存器，再解析寄存器内只读位与标量类型。</summary>
    public ModbusPoint(Device device, Tag tag, IReadOnlyList<IModbusValueCodec> codecs)
    {
        Id = tag.Id;
        Offset = tag.Offset;
        Type = tag.Type;
        Area = tag.Area;
        ReadFunction = Area switch
        {
            "Coil" => 1, "DiscreteInput" => 2, "HoldingRegister" => 3, "InputRegister" => 4,
            _ => throw Error($"未知数据区 {Area}")
        };
        _minimum = tag.Minimum;
        _maximum = tag.Maximum;
        _bit = tag.Bit;
        _little = Order(tag.ByteOrder ?? device.ByteOrder, "BigEndian", "LittleEndian");
        _lowWord = Order(tag.WordOrder ?? device.WordOrder, "HighFirst", "LowFirst");
        Readable = tag.Access != "WriteOnly";
        Writable = tag.Access != "ReadOnly";
        Mode = tag.WriteMode;
        Check(tag.Access);
        if (!IsBit && !_bit.HasValue)
            _codec = Type == "String" ? new ModbusStringCodec(tag.WordCount, tag.Encoding) : Resolve(codecs);
        Width = _codec?.Words(Type) ?? 1;
        ModbusPdu.ValidateRange(Offset, Width, IsBit ? 1 : 125);
        if (Mode == "Single" && Width != 1) throw Error("多字点不支持单写");
    }

    public string Id { get; }
    public string Type { get; }
    public string Area { get; }
    public string Mode { get; }
    public byte ReadFunction { get; }
    public bool IsBit => ReadFunction <= 2;
    public int Offset { get; }
    public int Width { get; }
    public int End => Offset + Width;
    public bool Readable { get; }
    public bool Writable { get; }

    /// <summary>位区、寄存器与写模式的组合必须有唯一含义。</summary>
    private void Check(string access)
    {
        if (string.IsNullOrWhiteSpace(Id)) throw Error("点位名为空");
        if (access is not ("ReadOnly" or "ReadWrite" or "WriteOnly")) throw Error("访问方式无效");
        if (Mode is not ("Auto" or "Single" or "Multiple")) throw Error("写入方式无效");
        if (Writable && ReadFunction is 2 or 4) throw Error("输入区不可写");
        if (IsBit && (Type != "Bool" || _bit.HasValue)) throw Error("位区只接受 Bool，不支持 Bit");
        if (_bit.HasValue && (Writable || _bit is < 0 or > 15 || Type != "Bool"))
            throw Error("寄存器内位必须是只读 Bool，位号 0 至 15");
        if (_minimum > _maximum) throw Error("下限大于上限");
        if (Type == "String" && (_minimum.HasValue || _maximum.HasValue))
            throw Error("字符串长度由寄存器数量限定，不接受数值上下限");
    }

    /// <summary>禁止插件重名时按加载顺序猜测编解码器。</summary>
    private IModbusValueCodec Resolve(IReadOnlyList<IModbusValueCodec> codecs)
    {
        var matches = codecs.Where(c => c.Words(Type) > 0).ToArray();
        return matches.Length == 1 ? matches[0] : throw Error($"类型 {Type} 没有唯一的编解码器");
    }

    /// <summary>字序名称必须与配置约定一致。</summary>
    private bool Order(string choice, string standard, string reversed)
    {
        if (choice == standard) return false;
        if (choice == reversed) return true;
        throw Error($"无效字序 {choice}");
    }

    /// <summary>偏移相对本次读请求，不能跨越相邻点边界。</summary>
    public object Decode(int start, ReadOnlySpan<byte> source)
    {
        int at = Offset - start;
        if (IsBit) return (source[at / 8] & 1 << (at % 8)) != 0;
        Span<byte> data = stackalloc byte[Width * 2];
        source.Slice(at * 2, data.Length).CopyTo(data);
        ModbusValueCodec.Reorder(data, _lowWord, _little);
        if (_bit.HasValue) return ((data[0] << 8 | data[1]) & (1 << _bit.Value)) != 0;
        object result = _codec!.Decode(Type, data);
        if (result is float f && !float.IsFinite(f) || result is double d && !double.IsFinite(d))
            throw new InvalidDataException($"点 {Id} 的浮点数无效。");
        return result;
    }

    /// <summary>单点或连续写先编码全部值，出错时不发送任何帧。</summary>
    public void Encode(int start, object value, Span<byte> data)
    {
        int at = Offset - start;
        if (value == null) throw Error("写入值为空");
        if (IsBit)
        {
            if (value is not bool bit) throw Error("线圈只能写入布尔值");
            if (bit) data[at / 8] |= (byte)(1 << (at % 8));
            return;
        }
        try
        {
            if (_minimum.HasValue || _maximum.HasValue)
            {
                decimal number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                if (number < _minimum || number > _maximum) throw Error("数值超出上下限");
            }
            var bytes = data.Slice(at * 2, Width * 2);
            _codec!.Encode(Type, value, bytes);
            ModbusValueCodec.Reorder(bytes, _lowWord, _little);
        }
        catch (Exception ex) when (ex is not DriverRejectedException)
        {
            throw Error($"数值编码失败，{ex.Message}");
        }
    }

    /// <summary>配置错误需能定位具体点名。</summary>
    private DriverRejectedException Error(string reason) => new($"点 {Id}，{reason}。");
}
