namespace Mugu.SharpHMI;

/// <summary>在启动通信前核对可写别名。符号按完整名称，寄存器按规范化位区间比较。</summary>
internal sealed class WriteTargets
{
    private readonly Dictionary<(string Channel, string Area),List<(long Start,long End,string Name)>> _ranges = [];

    /// <summary>共享物理站不能经两个名称绕过未决写锁。</summary>
    internal void Check(Device device, IDetailedPointDriver driver)
    {
        if (!device.AllowWrites) return;
        var targets = device.Tags.Where(t => t.Access != "ReadOnly").Select(t => (driver.TargetKey(t), t.Id));
        if (driver is IReservedWriteTargets reserved)
            targets = targets.Concat(reserved.ReservedTargets.Select(key => (key, "驱动专用区")));
        foreach (var (target, id) in targets)
        {
            var (area, start, end) = Parse(target);
            var key = (driver.ChannelKey, area);
            if (!_ranges.TryGetValue(key, out var ranges)) _ranges.Add(key, ranges = []);
            var name = $"{device.Id}.{id}";
            foreach (var prior in ranges)
                if (start < prior.End && prior.Start < end)
                    throw new ArgumentException($"可写目标重叠 {prior.Name} / {name}");
            ranges.Add((start, end, name));
        }
    }

    /// <summary>只识别显式三段数字区间，命名空间 URI 与任意符号保持原样。</summary>
    private static (string, long, long) Parse(string key)
    {
        var parts = key.Split(':');
        if (parts.Length == 3 && long.TryParse(parts[1], out var start) && long.TryParse(parts[2], out var bits))
        {
            if (start < 0 || bits <= 0) throw new ArgumentException("目标位区间无效");
            return (parts[0], start, checked(start + bits));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return (key, 0, 1);
    }
}
