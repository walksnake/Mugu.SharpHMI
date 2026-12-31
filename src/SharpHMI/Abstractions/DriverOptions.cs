using System.Globalization;

namespace Mugu.SharpHMI;

/// <summary>只传输普通文本配置和凭据引用，让 JSON 冻结与 WPF 使用同一契约。</summary>
public class DriverOption
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>避免拼错的协议选项落入危险的默认配置。</summary>
public sealed class ProtocolOptions
{
    private readonly Dictionary<string,string> _values = new(StringComparer.Ordinal);

    /// <summary>键名严格区分大小写，重复声明直接拒绝。</summary>
    public ProtocolOptions(IEnumerable<DriverOption> options, params string[] allowed)
    {
        foreach (var option in options)
        {
            if (!allowed.Contains(option.Key) || string.IsNullOrWhiteSpace(option.Value) ||
                !_values.TryAdd(option.Key, option.Value))
                throw new ArgumentException($"未知、重复或空的协议选项 {option.Key}");
        }
    }

    /// <summary>固定参数缺失时不能推测目标。</summary>
    public string Required(string key) => _values.TryGetValue(key, out var value) ? value :
        throw new ArgumentException($"缺少协议选项 {key}");

    /// <summary>回退值由各协议按设备类型指定。</summary>
    public string Get(string key, string fallback) => _values.GetValueOrDefault(key, fallback);

    /// <summary>显式前缀才按十六进制解释，避免隐式截断。</summary>
    public int Number(string key, int fallback, int min, int max)
    {
        var value = Get(key, fallback.ToString(CultureInfo.InvariantCulture));
        bool hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (int.TryParse(hex ? value[2..] : value, hex ? NumberStyles.HexNumber : NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var n) && n >= min && n <= max) return n;
        throw new ArgumentException($"协议选项 {key} 应在 {min} 至 {max} 之间");
    }
}
