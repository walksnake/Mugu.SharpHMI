using System.Text;

namespace Mugu.SharpHMI.Modbus;

/// <summary>固定若干连续寄存器存放文本，零填充，禁止截断多字节字符。</summary>
internal sealed class ModbusStringCodec : IModbusValueCodec
{
    private readonly int _words;
    private readonly Encoding _encoding;

    /// <summary>严格编码回退，防止批号中的非法字符静默变为问号。</summary>
    public ModbusStringCodec(int words, string encoding)
    {
        if (words is < 1 or > 125) throw new DriverRejectedException("字符串点 WordCount 要求 1 至 125 个连续字。");
        _words = words;
        _encoding = encoding.ToUpperInvariant() switch
        {
            "UTF-8" or "UTF8" => new UTF8Encoding(false, true),
            "ASCII" => Encoding.GetEncoding(20127, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            _ => throw new DriverRejectedException($"不支持的字符串编码 {encoding}。")
        };
    }

    /// <summary>寄存器数量固定，空字符串也占用同样地址范围。</summary>
    public int Words(string type) => type == "String" ? _words : 0;

    /// <summary>首个零字节作为结尾，填满缓冲区时允许没有终止符。</summary>
    public object Decode(string type, ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return _encoding.GetString(end < 0 ? bytes : bytes[..end]);
    }

    /// <summary>拒绝内嵌零和超长编码，完整覆盖旧批号剩余字节。</summary>
    public void Encode(string type, object value, Span<byte> bytes)
    {
        if (value is not string text || text.Contains('\0') || _encoding.GetByteCount(text) > bytes.Length)
            throw new DriverRejectedException($"文本含零字符、不是文本或超过 {bytes.Length} 字节。");
        bytes.Clear();
        _encoding.GetBytes(text, bytes);
    }
}
