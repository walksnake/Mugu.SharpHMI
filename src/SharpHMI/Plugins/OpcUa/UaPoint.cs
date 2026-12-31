using System.Globalization;
using System.Text;
using Opc.Ua;

namespace Mugu.SharpHMI.OpcUa;

/// <summary>持久键由命名空间 URI 与标识符组成，索引在每次连接后重新解析。</summary>
internal sealed class UaPoint
{
    internal string Id { get; }
    internal string Uri { get; }
    internal string Key { get; }
    internal bool Readable { get; }
    internal bool Writable { get; }
    internal BuiltInType NativeType { get; }
    private readonly object _identifier;
    private readonly int _maxBytes;
    private readonly decimal? _min;
    private readonly decimal? _max;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>禁止隐式结构体、数组以及通过寄存器位操作写 UA 标量。</summary>
    internal UaPoint(Tag tag)
    {
        var options = new ProtocolOptions(tag.Options, "NamespaceUri", "NativeType", "MaxBytes");
        Id = tag.Id;
        Uri = options.Required("NamespaceUri");
        if (!System.Uri.TryCreate(Uri, UriKind.Absolute, out _) || tag.Bit.HasValue || tag.WordCount != 0 ||
            tag.Access is not ("ReadOnly" or "ReadWrite" or "WriteOnly"))
            throw new ArgumentException($"OPC UA 点位配置无效 {Id}");
        _identifier = ParseAddress(tag.Address);
        Key = $"{Uri.Length}:{Uri}/{new NodeId(_identifier, 0)}";
        Readable = tag.Access != "WriteOnly";
        Writable = tag.Access != "ReadOnly";
        NativeType = TypeFor(tag.Type, options.Get("NativeType", ""));
        _min = tag.Minimum;
        _max = tag.Maximum;
        _maxBytes = options.Number("MaxBytes", 65535, 1, 1048576);
    }

    /// <summary>拒绝带不稳定 ns 索引的地址。数字须是十进制 UInt32。</summary>
    private static object ParseAddress(string address)
    {
        if (address.Length <= 2 || address[1] != '=') throw new ArgumentException("NodeId 语法错误");
        var text = address[2..];
        return address[0] switch
        {
            's' => text,
            'i' when uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) => id,
            'g' when Guid.TryParseExact(text, "D", out var guid) => guid,
            'b' => Convert.FromBase64String(text),
            _ => throw new ArgumentException("NodeId 类型或值无效")
        };
    }

    /// <summary>UA 的单字节整数通过显式 NativeType 映射为有界的 16 位逻辑值。</summary>
    private static BuiltInType TypeFor(string logical, string mapping) => (logical, mapping) switch
    {
        ("Bool", "") => BuiltInType.Boolean, ("Int16", "") => BuiltInType.Int16,
        ("UInt16", "") => BuiltInType.UInt16, ("Int32", "") => BuiltInType.Int32,
        ("UInt32", "") => BuiltInType.UInt32, ("Int64", "") => BuiltInType.Int64,
        ("UInt64", "") => BuiltInType.UInt64, ("Float32", "") => BuiltInType.Float,
        ("Float64", "") => BuiltInType.Double, ("String", "") => BuiltInType.String,
        ("UInt16", "Byte") => BuiltInType.Byte, ("Int16", "SByte") => BuiltInType.SByte,
        _ => throw new ArgumentException("UA 类型不支持或原生类型与点位声明不匹配")
    };

    /// <summary>未解析的命名空间只影响该点，不能改读索引 0。</summary>
    internal NodeId? Resolve(NamespaceTable namespaces)
    {
        int index = namespaces.GetIndex(Uri);
        return index is >= 0 and <= ushort.MaxValue ? new NodeId(_identifier, (ushort)index) : null;
    }

    /// <summary>原生读值应精确匹配标量类型，空值不能视为有效零值。</summary>
    internal object? Decode(object? value)
    {
        if (value is null || value is Array || TypeInfo.Construct(value).BuiltInType != NativeType) return null;
        return value switch
        {
            float f when !float.IsFinite(f) => null, double d when !double.IsFinite(d) => null,
            byte b => (ushort)b, sbyte b => (short)b,
            string s when Utf8.GetByteCount(s) > _maxBytes => null, _ => value
        };
    }

    /// <summary>服务层已经完成工程单位换算，驱动再检查边界与 UA 类型。</summary>
    internal object Encode(object value)
    {
        if (_min.HasValue || _max.HasValue)
        {
            var number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            if (number < _min || number > _max) throw new ArgumentOutOfRangeException(nameof(value));
        }
        object native = (NativeType, value) switch
        {
            (BuiltInType.Byte, ushort b) => checked((byte)b),
            (BuiltInType.SByte, short b) => checked((sbyte)b),
            _ => value
        };
        if (Decode(native) == null) throw new ArgumentException("写入值类型、长度或精度不符合 UA 节点");
        return native;
    }
}
