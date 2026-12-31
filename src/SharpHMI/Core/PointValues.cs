using System.Globalization;

namespace Mugu.SharpHMI;

/// <summary>集中校验类型、上下限与精度，预览和执行使用相同规则。</summary>
public static class PointValues
{
    /// <summary>禁止把小数悄悄四舍五入写到整数寄存器。</summary>
    public static object ConvertTo(object value, string type, CultureInfo? culture = null)
    {
        var ci = culture ?? CultureInfo.InvariantCulture;
        if (type == "String") return Convert.ToString(value, ci) ?? "";
        if (type == "Bool") return value switch
        {
            true or "true" or "True" or "1" => true,
            false or "false" or "False" or "0" => false,
            _ => throw new FormatException("需要布尔值")
        };
        if (type == "Float32" && value is float f && float.IsFinite(f)) return f;
        if (type == "Float64" && value is double d && double.IsFinite(d)) return d;
        decimal n = value is string text ? decimal.Parse(text, NumberStyles.Float, ci) : Convert.ToDecimal(value, ci);
        return type switch
        {
            "Decimal" => (object)n, "Float32" => (float)n, "Float64" => (double)n,
            _ when decimal.Truncate(n) != n => throw new FormatException("精度超出点位要求"),
            "Int16" => (short)n, "UInt16" => (ushort)n, "Int32" => (int)n, "UInt32" => (uint)n,
            "Int64" => (long)n, "UInt64" => (ulong)n, _ => throw new FormatException($"未知类型 {type}")
        };
    }

    /// <summary>先验证真实数值，再执行物理编码。</summary>
    internal static object Candidate(Tag tag, object value)
    {
        if (tag.Type == "String" && tag.WordCount > 0)
        {
            var text = (string)ConvertTo(value, tag.Type);
            var encoding = System.Text.Encoding.GetEncoding(tag.Encoding,
                System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ExceptionFallback);
            if (text.Contains('\0') || encoding.GetByteCount(text) > checked(tag.WordCount * 2))
                throw new FormatException($"文本长度超过允许的 {tag.WordCount * 2} 字节或包含空字符");
        }
        if (tag.Minimum != null || tag.Maximum != null)
        {
            var n = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            if (n < tag.Minimum || n > tag.Maximum)
                throw new ArgumentOutOfRangeException(tag.Id, $"超出范围 {tag.Minimum} – {tag.Maximum}");
        }
        return ConvertTo(value, tag.Type);
    }
}
