using System.Buffers.Binary;
using System.Text;

namespace Mugu.SharpHMI.TwinCatAds;

/// <summary>冻结逻辑类型、PLC 声明和限长规则，拒绝按字节数猜测有符号性。</summary>
internal sealed record AdsField(string Id, string Path, string Type, string Access, string PlcType, uint TypeId, int Size)
{
    public bool Writable => Access is "ReadWrite" or "WriteOnly";
    public bool Readable => Access != "WriteOnly";
    public Encoding? TextEncoding { get; init; }
    public decimal? Minimum { get; init; }
    public decimal? Maximum { get; init; }
    public byte[] Name => Encoding.UTF8.GetBytes(Path + '\0');

    /// <summary>使用 ADS 类型编号和 PLC 名称双重校验，BOOL 不允许被整字整数替代。</summary>
    public static AdsField From(Tag tag)
    {
        Validate(tag);
        if (tag.Type == "String") return StringField(tag);
        _ = new ProtocolOptions(tag.Options);
        (string plc, uint id, int bytes) = tag.Type switch
        {
            "Bool" => ("BOOL", 33u, 1),
            "Int16" => ("INT", 2u, 2), "UInt16" => ("UINT", 18u, 2),
            "Int32" => ("DINT", 3u, 4), "UInt32" => ("UDINT", 19u, 4),
            "Int64" => ("LINT", 20u, 8), "UInt64" => ("ULINT", 21u, 8),
            "Float32" => ("REAL", 4u, 4), "Float64" => ("LREAL", 5u, 8),
            _ => throw new ArgumentException($"{tag.Id} 的 ADS 类型不受支持。")
        };
        return new(tag.Id, tag.Address, tag.Type, tag.Access, plc, id, bytes)
            { Minimum = tag.Minimum, Maximum = tag.Maximum };
    }

    /// <summary>静态拦截空地址、截断符、寄存器映射和非预期权限。</summary>
    private static void Validate(Tag tag)
    {
        if (string.IsNullOrWhiteSpace(tag.Id) || string.IsNullOrWhiteSpace(tag.Address) ||
            tag.Address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            Encoding.UTF8.GetByteCount(tag.Address) > 1023 || tag.Minimum > tag.Maximum)
            throw new ArgumentException($"无效的 ADS 点位 {tag.Id}");
        if (tag.Area != "HoldingRegister" || tag.Offset != 0 || tag.Bit != null || tag.WordCount != 0 ||
            tag.ByteOrder != null || tag.WordOrder != null || tag.WriteMode != "Auto")
            throw new ArgumentException("ADS 符号不能混入寄存器参数。");
        if (tag.Access is not ("ReadOnly" or "ReadWrite" or "WriteOnly"))
            throw new ArgumentException($"{tag.Id} 的权限无效。");
    }

    /// <summary>容量按 PLC 声明计算，不包含结尾的零字符。窄字符串编码需显式匹配现场。</summary>
    private static AdsField StringField(Tag tag)
    {
        var options = new ProtocolOptions(tag.Options, "Capacity", "PlcType");
        var capacity = options.Number("Capacity", -1, 1, 4095);
        var type = options.Get("PlcType", "STRING");
        if (tag.Access != "ReadOnly" || type is not ("STRING" or "WSTRING"))
            throw new ArgumentException("只支持限长只读的 STRING 或 WSTRING。");
        var wide = type == "WSTRING";
        var encoding = wide ? new UnicodeEncoding(false, false, true) :
            Encoding.GetEncoding(tag.Encoding, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        if (!wide && encoding.CodePage is not (65001 or 20127 or 28591))
            throw new ArgumentException("窄字符串采用 UTF-8、ASCII 或 ISO-8859-1。");
        return new(tag.Id, tag.Address, tag.Type, tag.Access, $"{type}({capacity})",
            wide ? 31u : 30u, (capacity + 1) * (wide ? 2 : 1)) { TextEncoding = encoding };
    }

    /// <summary>对照 F009 返回的 AdsSymbolEntry。主记录后可以有额外属性和类型签名。</summary>
    public string? Check(ReadOnlySpan<byte> entry)
    {
        if (entry.Length < 30) return "ADS 符号元数据缺失";
        int name = BinaryPrimitives.ReadUInt16LittleEndian(entry[24..]);
        int type = BinaryPrimitives.ReadUInt16LittleEndian(entry[26..]);
        int comment = BinaryPrimitives.ReadUInt16LittleEndian(entry[28..]);
        uint total = BinaryPrimitives.ReadUInt32LittleEndian(entry);
        if (total < 33 + name + type + comment || total > entry.Length || entry[30 + name] != 0 ||
            entry[31 + name + type] != 0 || entry[32 + name + type + comment] != 0)
            return "ADS 符号记录长度无效";
        if (!Encoding.UTF8.GetString(entry.Slice(30, name)).Equals(Path, StringComparison.OrdinalIgnoreCase))
            return "ADS 符号路径不匹配";
        string plc = Encoding.ASCII.GetString(entry.Slice(31 + name, type)).Replace(" ", "");
        if (BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]) != Size ||
            BinaryPrimitives.ReadUInt32LittleEndian(entry[16..]) != TypeId ||
            !plc.Equals(PlcType, StringComparison.OrdinalIgnoreCase)) return $"ADS 符号类型或长度变化，要求 {PlcType}";
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(entry[20..]);
        if ((flags & 0xD6) != 0) return "ADS 符号属于位域、引用或方法";
        return Writable && (flags & 0x20) != 0 ? "ADS 符号限制为只读" : null;
    }
}
