using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Mugu.SharpHMI.TwinCatAds;

/// <summary>每个逻辑站持有独立 SDK 客户端。插件创建时只验证静态配置，不建立路由。</summary>
public sealed class TwinCatAdsProvider(TimeProvider? clock = null, ILoggerFactory? logging = null) : IDriverProvider
{
    /// <summary>连接身份来自 NetId 和 AmsPort，禁止混入 Host 与 Port。</summary>
    public bool? UsesHostPort => false;

    /// <summary>协议标识与 NuGet 包名分离。</summary>
    public bool Supports(string driver) => driver == "TwinCatAds";

    /// <summary>把可变宿主配置冻结为驱动自己的只读计划。</summary>
    public IPointDriver Create(Device device)
    {
        if (!Supports(device.Driver)) throw new ArgumentException("驱动必须是 TwinCatAds。");
        var options = new AdsOptions(device);
        var factory = logging ?? NullLoggerFactory.Instance;
        return new AdsDriver(options, clock ?? TimeProvider.System, factory);
    }
}

/// <summary>只解释 AMS 参数。设备的 Modbus 默认地址绝不能被误作 ADS 端口。</summary>
internal sealed class AdsOptions
{
    public string NetId { get; }
    public int AmsPort { get; }
    public int RouterPort { get; }
    public int Timeout { get; }
    public int BatchCount { get; }
    public int BatchBytes { get; }
    public int Cycle { get; }
    public int QueueCapacity { get; }
    public bool Subscribe { get; }
    public bool Writable { get; }
    public Dictionary<string, AdsField> Fields { get; }
    public string Channel => $"TwinCatAds:{NetId}:{AmsPort}";

    /// <summary>只允许向本机测试路由显式指定端口，正常使用现场已配置的 Router。</summary>
    internal AdsOptions(Device device)
    {
        var o = new ProtocolOptions(device.Options, "NetId", "AmsPort", "Acquisition", "LoopbackRouterPort",
            "MaxBatchItems", "MaxBatchBytes", "NotificationCycleMs", "NotificationCapacity");
        NetId = ParseNetId(o.Required("NetId"));
        AmsPort = o.Number("AmsPort", 851, 1, 65535);
        RouterPort = o.Number("LoopbackRouterPort", 0, 0, 65535);
        Subscribe = o.Get("Acquisition", "Poll") switch
        {
            "Poll" => false, "Notify" => true, _ => throw new ArgumentException("Acquisition 应为 Poll 或 Notify。")
        };
        Timeout = device.TimeoutMs > 0 ? device.TimeoutMs : throw new ArgumentException("ADS 超时必须为正数。");
        BatchCount = o.Number("MaxBatchItems", 128, 1, 500);
        BatchBytes = o.Number("MaxBatchBytes", 32768, 16, 65535);
        Cycle = o.Number("NotificationCycleMs", 100, 1, 60000);
        QueueCapacity = o.Number("NotificationCapacity", 1024, 1, 65536);
        Writable = device.AllowWrites;
        Fields = device.Tags.Select(AdsField.From).ToDictionary(f => f.Id, StringComparer.Ordinal);
        Validate(device);
    }

    /// <summary>避免同一目标使用非标准拼写绕过写入冲突检测。</summary>
    private static string ParseNetId(string text)
    {
        var numbers = text.Split('.');
        if (numbers.Length != 6 || numbers.Any(s => !byte.TryParse(s, NumberStyles.None,
            CultureInfo.InvariantCulture, out var n) || s != n.ToString(CultureInfo.InvariantCulture)) ||
            text is "0.0.0.0.0.0" or "255.255.255.255.255.255")
            throw new ArgumentException("NetId 应为六个十进制字节。");
        return text;
    }

    /// <summary>禁止依赖其他协议的连接和字节布局参数。</summary>
    private void Validate(Device device)
    {
        if (device.Host != "127.0.0.1" || device.Port != 502 || device.UnitId != 1 ||
            device.ByteOrder != "BigEndian" || device.WordOrder != "HighFirst" || AmsPort == 48898)
            throw new ArgumentException("请用 NetId 和 AmsPort 指定目标 PLC 实例。");
        if (Fields.Count == 0 || Fields.Values.Any(f => f.Size + 4 > BatchBytes))
            throw new ArgumentException("点表为空或单项超过 ADS 批读限制。");
        foreach (var group in Fields.Values.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            if (group.Count(f => f.Writable) > 1) throw new ArgumentException($"重复可写符号 {group.Key}");
    }
}
