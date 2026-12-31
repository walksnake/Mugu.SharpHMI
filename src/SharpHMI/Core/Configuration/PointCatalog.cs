using System.Text.Json;

namespace Mugu.SharpHMI;

/// <summary>业务点保留原始地址，仅由显式动作开放可写范围。</summary>
public sealed record PointDefinition(string Key, string Address, string Type, bool Command = false,
    ActionRule[]? Actions = null, string Initial = "0", bool Frozen = false);

/// <summary>点表仅装配已选择的设备，由宿主决定环境和站点来源。</summary>
public sealed class PointCatalog
{
    private readonly Dictionary<string, PointDefinition> _points = [];
    public IReadOnlyDictionary<string, PointDefinition> Points => _points;

    /// <summary>从实际设备声明解析有效地址，未装载点仍可通过原号查找。</summary>
    public static PointAddress Resolve(Device device, PointDefinition point)
    {
        var prefix = device.Id + ".";
        if (!point.Key.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"点位 {point.Key} 不属于站点 {device.Id}");
        string id = point.Key[prefix.Length..];
        return new(point.Address, device.Tags.SingleOrDefault(t => t.Id == id)?.Address);
    }

    /// <summary>解析错误带来源，便于启动前定位配置。</summary>
    public static T[] Load<T>(string path)
    {
        try { return JsonSerializer.Deserialize<T[]>(File.ReadAllBytes(path)) ?? throw new InvalidDataException(path); }
        catch (JsonException ex) { throw new InvalidDataException($"{path} {ex.Path} 配置解析失败", ex); }
    }

    /// <summary>跨文件重复键不允许按读取顺序覆盖。</summary>
    public void Add(IEnumerable<PointDefinition> points)
    {
        foreach (var point in points)
        {
            var parts = point.Key.Split('.');
            if (parts.Length != 2 || string.IsNullOrWhiteSpace(point.Address))
                throw new InvalidDataException($"点位缺少站名或地址 {point.Key}");
            foreach (var part in parts) HmiSettings.ValidateName(part);
            if (!_points.TryAdd(point.Key, point)) throw new InvalidDataException($"点位重复 {point.Key}");
            if (!point.Command && point.Actions is { Length: > 0 })
                throw new InvalidDataException($"只读点不能声明写动作 {point.Key}");
        }
    }

    /// <summary>有核准地址清单时仅装载清单内的只读点，不使用候选地址补缺。</summary>
    public void Install(Device device, ICollection<PointAction> actions, IReadOnlyDictionary<string, string>? verified = null)
    {
        if (verified != null && device.AllowWrites) throw new InvalidDataException("核准子集仅允许只读设备");
        foreach (var point in _points.Values.Where(p => p.Key.StartsWith(device.Id + ".", StringComparison.Ordinal)))
        {
            var id = point.Key[(device.Id.Length + 1)..];
            var address = verified == null ? point.Address : verified.GetValueOrDefault(id);
            if (string.IsNullOrWhiteSpace(address)) continue;
            var rules = point.Actions ?? [];
            bool editable = device.AllowWrites && point.Command && !point.Frozen && rules.Length > 0;
            device.Tags.Add(new Tag { Id = id, Address = address, Type = point.Type,
                Initial = point.Initial, Access = editable ? "ReadWrite" : "ReadOnly" });
            if (!editable) continue;
            foreach (var rule in rules) actions.Add(Create(point, rule));
        }
    }

    /// <summary>数值入口提交工程值，倍率只由引擎应用一次。</summary>
    private static PointAction Create(PointDefinition point, ActionRule rule) => new()
    {
        Id = rule.Name(point.Key), Target = point.Key, Rule = rule, Confirm = false,
        InputType = point.Type == "Bool" ? "Bool" : "Decimal",
        Operation = rule.Kind == "Jog" ? "Set" : "Write"
    };
}
