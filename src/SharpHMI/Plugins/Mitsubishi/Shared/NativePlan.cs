namespace Mugu.SharpHMI.Native;

/// <summary>同码、同单位的一段读取。单点显式核对和发送不复用邻点。</summary>
internal sealed record Block(byte Code, bool Bits, long Start, int Count, NativePoint[] Points)
{
    /// <summary>写入只能覆盖明确的一个逻辑点。</summary>
    internal static Block Single(NativePoint point)
        => new(point.Address.Code, point.Address.Bits, point.Address.Start, point.Width, [point]);
}

/// <summary>按区间规划读写，遇到未定义空洞或设备限制立即拆帧。</summary>
internal sealed class NativePlan
{
    private readonly Dictionary<string, NativePoint> _points = new(StringComparer.Ordinal);
    public IReadOnlyList<Block> Reads { get; }
    public NativePoint this[string id] => _points.TryGetValue(id, out var point) ? point
        : throw new ArgumentException($"未知点位 {id}。");

    /// <summary>聚合配置诊断，让无效配置在启用通信前失败。</summary>
    public NativePlan(Device device, int maxWords, int maxBits, Func<Tag, NativePoint> parse)
    {
        List<string> errors = [];
        foreach (var tag in device.Tags)
        {
            try
            {
                var point = parse(tag);
                if (point.Width > (point.Address.Bits ? maxBits : maxWords)) throw new ArgumentException("单点超过每帧上限。");
                if (!_points.TryAdd(point.Id, point)) throw new ArgumentException("重复点名。");
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
            {
                errors.Add($"{device.Id}.{tag.Id} ({tag.Address}) {ex.Message}");
            }
        }
        if (errors.Count > 0) throw new ArgumentException(string.Join("；", errors));
        CheckOverlap();
        Reads = _points.Values.Where(p => p.Readable).GroupBy(p => p.Address.Code)
            .SelectMany(g => Merge(g, g.First().Address.Bits ? maxBits : maxWords)).ToArray();
        if (Reads.Count == 0) throw new ArgumentException($"{device.Id} 至少需要一个独立可读点。");
    }

    /// <summary>同一区的位和字都还原为位区间，避免不同写法覆盖同一个目标。</summary>
    private void CheckOverlap()
    {
        string? area = null;
        long end = 0;
        foreach (var point in _points.Values.Where(p => p.Writable)
                     .OrderBy(p => p.Address.Area, StringComparer.Ordinal).ThenBy(p => p.Address.FirstBit))
        {
            if (area == point.Address.Area && point.Address.FirstBit < end)
                throw new ArgumentException($"可写点 {point.Id} 与同区其他点重叠。");
            area = point.Address.Area;
            end = point.Address.FirstBit + point.BitCount;
        }
    }

    /// <summary>只读别名可复用同一帧，多字值不能被拆开。</summary>
    private static IEnumerable<Block> Merge(IEnumerable<NativePoint> points, int limit)
    {
        List<NativePoint> active = [];
        long start = 0, end = 0;
        foreach (var item in points.OrderBy(p => p.Address.Start).ThenByDescending(p => p.Width))
        {
            long nextEnd = item.Address.Start + item.Width;
            if (active.Count > 0 && (item.Address.Start > end || nextEnd - start > limit))
            {
                yield return new(item.Address.Code, item.Address.Bits, start, (int)(end - start), [.. active]);
                active.Clear();
            }
            if (active.Count == 0) start = item.Address.Start;
            end = Math.Max(end, nextEnd);
            active.Add(item);
        }
        if (active.Count > 0)
            yield return new(active[0].Address.Code, active[0].Address.Bits, start, (int)(end - start), [.. active]);
    }
}
