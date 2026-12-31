using System.Globalization;
using System.Windows.Controls;

namespace Mugu.SharpHMI.Wpf;

/// <summary>数字键盘只修改草稿，提交前检查编辑期间的版本、工程范围及原始类型。</summary>
public sealed class NumericEditor : TextBox
{
    private long _version;
    private object? _original;
    public string RawType { get; set; } = "Decimal";
    public decimal? Minimum { get; set; }
    public decimal? Maximum { get; set; }
    public decimal WriteFactor { get; set; } = 1;

    /// <summary>先冻结设备反馈，不在采样回调中更新编辑内容。</summary>
    public void Begin(object raw, long version, string displayed)
    {
        _original = raw;
        _version = version;
        Text = displayed;
        SelectAll();
    }

    /// <summary>调用者必须在明确确认后另行提交预览，失焦或取消不产生请求。</summary>
    public object Candidate(object? current, long version)
    {
        if (_original == null || version != _version || !Equals(current, _original))
            throw new InvalidOperationException("设备值已变化，请重新核对。");
        var value = Parse(Text, CultureInfo.CurrentCulture);
        if (value < Minimum || value > Maximum || WriteFactor == 0)
            throw new ArgumentOutOfRangeException(nameof(Text), "数值超出允许范围或倍率无效。");
        return PointValues.ConvertTo(value * WriteFactor, RawType);
    }

    /// <summary>两种输入路径都禁止指数和隐式千位分隔。</summary>
    internal static decimal Parse(string text, CultureInfo culture) =>
        decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, culture, out var value)
            ? value : throw new FormatException("请输入有效数字。");
}
