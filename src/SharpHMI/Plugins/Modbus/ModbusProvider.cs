using Mugu.SharpHMI.Modbus.Transport;

namespace Mugu.SharpHMI.Modbus;

/// <summary>按应用持有共享通道池，支持宿主通过依赖注入扩展寄存器类型。</summary>
public sealed class ModbusProvider : IDriverProvider
{
    private readonly ChannelPool _pool = new();
    private readonly IModbusValueCodec[] _codecs;

    /// <summary>保留标准数值类型，避免插件悄悄覆盖已有类型。</summary>
    public ModbusProvider(IEnumerable<IModbusValueCodec>? codecs = null)
        => _codecs = [new ModbusValueCodec(), .. codecs ?? []];

    /// <summary>标准 TCP 网关与原始串口透传明确区分。</summary>
    public bool Supports(string driver) => driver is "ModbusTcp" or "ModbusRtu" or "ModbusRtuOverTcp";

    /// <summary>只冻结配置，不在应用初始化阶段连接 PLC。</summary>
    public IPointDriver Create(Device device)
    {
        if (!Supports(device.Driver)) throw new DriverRejectedException($"未知传输 {device.Driver}。");
        if (device.TimeoutMs <= 0) throw new DriverRejectedException("通信超时必须大于零。");
        var endpoint = Endpoint.From(device);
        var planner = new ModbusPlanner(device, _codecs);
        var channel = _pool.Acquire(endpoint, device.UnitId, planner);
        return new ModbusDriver(_pool, channel, planner, device.UnitId, device.TimeoutMs);
    }
}
