using System.Text;
using System.Text.RegularExpressions;
using S7.Net;
using Wire = S7.Net.Types;

namespace Mugu.SharpHMI.S7;

/// <summary>在打开连接之前把地址固定为明确的字节和位范围。</summary>
internal sealed partial record S7Point(Tag Tag, DataType Area, int Db, int Start, int Size, int? Bit, Encoding? Text)
{
    internal string PhysicalKey => $"{(byte)Area:X2}.{Db}:{Start * 8 + (Bit ?? 0)}:{(Bit == null ? Size * 8 : 1)}";

    /// <summary>DB 明确标注宽度，M/I/Q 的位形式不额外写 X。</summary>
    [GeneratedRegex(@"^(?:DB([0-9]{1,5})\.DB([XBWD])|([MIQ])([BWD]?))([0-9]{1,5})(?:\.([0-7]))?\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Format();

    /// <summary>按声明宽度校验类型，防止覆盖相邻 PLC 变量。</summary>
    internal static S7Point Parse(Tag tag)
    {
        var options = new ProtocolOptions(tag.Options, "Capacity");
        if (tag.WordCount != 0) throw new ArgumentException("S7 字符串使用 Capacity 声明容量");
        var match = Format().Match(tag.Address);
        if (!match.Success) throw new ArgumentException($"无效的 S7 地址 {tag.Address}");
        string field(int i) => match.Groups[i].Value;
        var area = field(3) switch { "I" => DataType.Input, "Q" => DataType.Output, "M" => DataType.Memory, _ => DataType.DataBlock };
        int db = field(1) == "" ? 0 : int.Parse(field(1));
        if (db > 65535 || area == DataType.DataBlock && db == 0) throw new ArgumentException("DB 编号应为 1 至 65535");
        int start = int.Parse(field(5));
        int? bit = field(6) == "" ? null : int.Parse(field(6));
        string width = field(2) + field(4);
        int size = SizeOf(tag, width, bit, options);
        if (start + size > 65536) throw new ArgumentException("S7 访问超出字节范围");
        if (tag.Access != "ReadOnly" && (area is DataType.Input or DataType.Output || width == "B"))
            throw new ArgumentException($"只读 S7 地址 {tag.Address}");
        return new(tag, area, db, start, size, bit, tag.Type == "String" ? Codec(tag) : null);
    }

    /// <summary>标准 STRING 采用单字节字符，显式拒绝多字节和替换字符。</summary>
    private static Encoding Codec(Tag tag)
    {
        var codec = Encoding.GetEncoding(tag.Encoding, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        return codec.IsSingleByte ? codec : throw new ArgumentException("标准 STRING 请声明 ASCII 或 ISO-8859-1 等单字节编码");
    }

    /// <summary>位选择器和字段类型必须同时匹配。</summary>
    private static int SizeOf(Tag tag, string width, int? bit, ProtocolOptions options)
    {
        if (tag.Type != "String" && tag.Options.Count != 0) throw new ArgumentException("仅 STRING 可声明容量");
        return (width, tag.Type, bit) switch
        {
            ("X" or "", "Bool", not null) => 1,
            ("B", "UInt16", null) => 1,
            ("W", "Int16" or "UInt16", null) => 2,
            ("D", "Int32" or "UInt32" or "Float32", null) => 4,
            ("B", "String", null) => 2 + options.Number("Capacity", 0, 1, 254),
            _ => throw new ArgumentException($"S7 地址和类型不匹配 {tag.Address} {tag.Type}")
        };
    }

    /// <summary>跨点批读发生字符损坏时，只标记当前点。</summary>
    internal DriverSample Decode(byte[] buffer, int offset, long stamp)
    {
        var bytes = buffer.AsSpan(offset, Size).ToArray();
        try
        {
            object value = Tag.Type switch
            {
                "Bool" => (bytes[0] & 1 << Bit!.Value) != 0,
                "UInt16" when Size == 1 => (ushort)bytes[0],
                "UInt16" => Wire.Word.FromByteArray(bytes),
                "Int16" => Wire.Int.FromByteArray(bytes),
                "Int32" => Wire.DInt.FromByteArray(bytes),
                "UInt32" => Wire.DWord.FromByteArray(bytes),
                "Float32" when float.IsFinite(Wire.Real.FromByteArray(bytes)) => Wire.Real.FromByteArray(bytes),
                "String" when bytes[0] == Size - 2 && bytes[1] <= bytes[0] => Text!.GetString(bytes, 2, bytes[1]),
                _ => throw new FormatException("S7 浮点或文本长度异常")
            };
            return new(Tag.Id, value, ObservedAt: stamp);
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
        {
            return new(Tag.Id, null, PointQuality.Bad, ex.Message, stamp);
        }
    }

    /// <summary>位写只发一个位值，不做整个字节的读改写。</summary>
    internal byte[] Encode(object value) => (Tag.Type, value) switch
    {
        ("Bool", bool bit) => [bit ? (byte)1 : (byte)0],
        ("UInt16", ushort n) => Wire.Word.ToByteArray(n),
        ("Int16", short n) => Wire.Int.ToByteArray(n),
        ("Int32", int n) => Wire.DInt.ToByteArray(n),
        ("UInt32", uint n) => Wire.DWord.ToByteArray(n),
        ("Float32", float n) when float.IsFinite(n) => Wire.Real.ToByteArray(n),
        _ => throw new ArgumentException("S7 写入类型不匹配")
    };
}
