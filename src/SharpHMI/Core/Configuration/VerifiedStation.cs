namespace Mugu.SharpHMI;

/// <summary>现场清单只提供地址和路由，驱动和写权限由宿主控制。</summary>
public sealed record VerifiedStation(string Id, string Host, int Port, Dictionary<string, string> Options,
    Dictionary<string, string> Addresses)
{
    /// <summary>空清单可显式表示未核准任何点，缺失清单绝不回退到原始地址。</summary>
    public Device CreateReadOnly(string driver, params string[] required)
    {
        if (Addresses == null || Options == null || required.Any(k => string.IsNullOrWhiteSpace(Options.GetValueOrDefault(k))))
            throw new InvalidDataException($"站点 {Id} 缺少核准地址表或路由参数。");
        if (Addresses.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value)))
            throw new InvalidDataException($"站点 {Id} 核准地址或点名为空。");
        var device = new Device { Id = Id, Driver = driver, Host = Host, Port = Port, AllowWrites = false };
        foreach (var (key, value) in Options) device.Options.Add(new() { Key = key, Value = value });
        return device;
    }
}

/// <summary>诊断保留来源和装载地址，避免用原始编号解释核准后的采样。</summary>
public readonly record struct PointAddress(string Original, string? Installed)
{
    /// <summary>对用户明确指出没有参与采集的点。</summary>
    public override string ToString() => Installed == Original ? Original : $"{Original} → {Installed ?? "未装载"}";
}
