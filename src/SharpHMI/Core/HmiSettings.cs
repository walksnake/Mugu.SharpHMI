namespace Mugu.SharpHMI;

/// <summary>启动时传入点表与动作声明，不让页面持有设备连接。</summary>
public sealed class HmiSettings
{
    public string DefaultDevice { get; set; } = "";
    public List<Device> Devices { get; } = [];
    public List<ComputedTag> Calculations { get; } = [];
    public List<PointAction> Actions { get; } = [];

    /// <summary>只有明确指定默认设备的单站应用可以使用短名。</summary>
    public string Resolve(string id) => id.Contains('.') || DefaultDevice == "" || Devices.Count != 1
        ? id : $"{DefaultDevice}.{id}";

    /// <summary>拒绝无效、重复或会产生歧义的名字。</summary>
    internal Dictionary<string, Tag> Validate()
    {
        var ids = new HashSet<string> { "Calc" };
        var tags = new Dictionary<string, Tag>();
        foreach (var device in Devices)
        {
            ValidateName(device.Id);
            if (!ids.Add(device.Id) || device.PollIntervalMs <= 0 || device.TimeoutMs <= 0)
                throw new ArgumentException($"设备重复或时间参数无效 {device.Id}");
            foreach (var tag in device.Tags)
            {
                ValidateName(tag.Id);
                var key = $"{device.Id}.{tag.Id}";
                if (!tags.TryAdd(key, tag) || tag.MaxAgeMs <= 0 || tag.Minimum > tag.Maximum ||
                    tag.Access is not ("ReadOnly" or "ReadWrite" or "WriteOnly"))
                    throw new ArgumentException($"点位配置无效 {key}");
            }
        }
        if (DefaultDevice != "" && (Devices.Count != 1 || Devices[0].Id != DefaultDevice))
            throw new ArgumentException("仅单站支持唯一默认设备");
        return tags;
    }

    /// <summary>保留路径分隔符、参数分隔符和输入占位符。</summary>
    internal static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['.', ',', '$']) >= 0 || name != name.Trim())
            throw new ArgumentException($"标识无效 {name}");
    }
}

/// <summary>声明只在明确开启的设备与点位上允许本地操作，宿主可替换身份策略。</summary>
public sealed class LocalPolicy(Action<Guid, string, string> log) : IWritePolicy
{
    public string Operator => "Local";
    /// <summary>仍需通过设备、点表、质量和确认检查。</summary>
    public bool Authorize(string target, string action) => true;
    /// <summary>审计输出交给宿主日志。</summary>
    public void Record(Guid requestId, string target, string status) => log(requestId, target, status);
}
