namespace Mugu.SharpHMI.Modbus;

/// <summary>一个读块只跨相同区的连续地址，不补空洞。</summary>
internal sealed record ReadBlock(int Start, byte[] Request, ModbusPoint[] Members);

/// <summary>设备声明的能力和写权限在设备创建时冻结。</summary>
internal sealed class ModbusPlanner
{
    private readonly Dictionary<string, ModbusPoint> _byId = new(StringComparer.Ordinal);
    private readonly HashSet<byte> _allowed = [];
    private readonly int _readBits, _readWords, _writeBits, _writeWords;
    private readonly bool _enabled;

    /// <summary>在建立任何物理连接前检查越界、功能码和歧义。</summary>
    public ModbusPlanner(Device device, IReadOnlyList<IModbusValueCodec> codecs)
    {
        _enabled = device.AllowWrites;
        _readBits = Limit(device.MaxReadBits, 2000);
        _readWords = Limit(device.MaxReadRegisters, 125);
        _writeBits = Limit(device.MaxWriteBits, 1968);
        _writeWords = Limit(device.MaxWriteRegisters, 123);
        foreach (string function in device.AllowedFunctions.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!byte.TryParse(function, out byte code) || code is not (1 or 2 or 3 or 4 or 5 or 6 or 15 or 16))
                throw new DriverRejectedException($"不支持功能码 {function}。");
            _allowed.Add(code);
        }
        foreach (var tag in device.Tags)
        {
            var point = new ModbusPoint(device, tag, codecs);
            if (!_byId.TryAdd(point.Id, point)) throw new DriverRejectedException($"重复点名 {point.Id}。");
            if (point.Readable) Require(point.ReadFunction, point.Id);
            if (point.Writable) WriteFunction(point, point.Width);
        }
        CheckWrites();
        Reads = _byId.Values.Where(t => t.Readable).GroupBy(t => t.ReadFunction).SelectMany(Plan).ToArray();
    }

    public IReadOnlyList<ReadBlock> Reads { get; }

    /// <summary>将写范围按物理位或字登记，让同站别名不能绕过逻辑点互斥。</summary>
    internal IEnumerable<(byte Unit, byte Area, int Offset)> Targets(byte unit)
    {
        if (!_enabled) yield break;
        foreach (var point in _byId.Values.Where(p => p.Writable))
            for (int at = point.Offset; at < point.End; at++)
                yield return (unit, point.ReadFunction, at);
    }

    /// <summary>限制只取厂商和协议上限中较小值。</summary>
    private static int Limit(int value, int maximum) => value > 0
        ? Math.Min(value, maximum) : throw new DriverRejectedException("设备读写上限必须大于零。");

    /// <summary>同一区域内可写点不能共用物理字或位。</summary>
    private void CheckWrites()
    {
        int end = 0;
        byte group = 0;
        foreach (var point in _byId.Values.Where(t => t.Writable).OrderBy(t => t.ReadFunction).ThenBy(t => t.Offset))
        {
            if (group == point.ReadFunction && point.Offset < end)
                throw new DriverRejectedException($"可写点 {point.Id} 与其他点重叠。");
            group = point.ReadFunction;
            end = point.End;
        }
    }

    /// <summary>合并重复或相邻读取。新点无法完整装入当前帧时，另起一帧。</summary>
    private IEnumerable<ReadBlock> Plan(IGrouping<byte, ModbusPoint> group)
    {
        int max = group.Key <= 2 ? _readBits : _readWords;
        List<ModbusPoint> members = [];
        int start = 0, end = 0;
        foreach (var item in group.OrderBy(t => t.Offset).ThenByDescending(t => t.Width))
        {
            ModbusPdu.ValidateRange(item.Offset, item.Width, max);
            if (members.Count > 0 && (item.Offset > end || item.End - start > max))
            {
                yield return new(start, ModbusPdu.Read(group.Key, start, end - start), [.. members]);
                members.Clear();
            }
            if (members.Count == 0) start = item.Offset;
            end = Math.Max(end, item.End);
            members.Add(item);
        }
        if (members.Count > 0) yield return new(start, ModbusPdu.Read(group.Key, start, end - start), [.. members]);
    }

    /// <summary>对传入点重新核对物理身份，防止跨设备同名点误写。</summary>
    private ModbusPoint Target(Tag tag)
    {
        if (!_enabled || !_byId.TryGetValue(tag.Id, out var point) || !point.Writable ||
            point.Area != tag.Area || point.Offset != tag.Offset || point.Type != tag.Type ||
            tag.Access is not ("ReadWrite" or "WriteOnly"))
            throw new DriverRejectedException($"点 {tag.Id} 不允许写入或配置不符。");
        return point;
    }

    /// <summary>批量命令一次性限定连续目标，不把独立点击合并成写操作。</summary>
    public byte[] Write(IReadOnlyList<(Tag Tag, object Value)> values)
    {
        if (values.Count == 0) throw new DriverRejectedException("连续写入至少需要一个点。");
        var pairs = values.Select(v => (Point: Target(v.Tag), v.Value)).ToArray();
        var first = pairs[0].Point;
        int end = first.Offset;
        foreach (var (point, _) in pairs)
        {
            if (first.Area != point.Area || point.Offset != end || (pairs.Length > 1 && point.Mode == "Single"))
                throw new DriverRejectedException("连续写要求同区、顺序、无空洞且允许批量写入。");
            end = point.End;
        }
        int count = end - first.Offset;
        byte function = WriteFunction(first, count);
        byte[] payload = new byte[ModbusPdu.ByteCount(function, count)];
        foreach (var (point, value) in pairs) point.Encode(first.Offset, value, payload);
        return ModbusPdu.Write(function, first.Offset, count, payload);
    }

    /// <summary>禁用的功能码在发送前报错，不能发生试写和自动降级。</summary>
    private byte WriteFunction(ModbusPoint point, int count)
    {
        ModbusPdu.ValidateRange(point.Offset, count, point.IsBit ? _writeBits : _writeWords);
        bool multiple = count > 1 || point.Mode == "Multiple";
        byte function = (point.IsBit, multiple) switch
        {
            (true, false) => 5, (false, false) => 6, (true, true) => 15, _ => 16
        };
        Require(function, point.Id);
        return function;
    }

    /// <summary>将能力冲突定位到点表项。</summary>
    private void Require(byte function, string id)
    {
        if (!_allowed.Contains(function)) throw new DriverRejectedException($"点 {id} 要求禁用的功能码 FC{function:D2}。");
    }
}
