namespace Mugu.SharpHMI.Modbus.Transport;

/// <summary>每个应用只在同一网关或串口上持有一条连接。</summary>
internal sealed class ChannelPool
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ChannelScheduler> _channels = [];

    /// <summary>同一物理串口拒绝冲突参数，防止下一个站悄悄改变串行格式。</summary>
    public ChannelScheduler Acquire(Endpoint endpoint, byte unit, ModbusPlanner planner)
    {
        lock (_gate)
        {
            if (!_channels.TryGetValue(endpoint.Key, out var channel))
                _channels.Add(endpoint.Key, channel = new ChannelScheduler(endpoint));
            if (channel.Endpoint != endpoint)
                throw new DriverRejectedException($"通道 {endpoint.Host} 参数冲突。");
            if (channel.Targets.Overlaps(planner.Targets(unit)))
                throw new DriverRejectedException($"通道 {endpoint.Host} 站 {unit} 存在已注册的可写地址。");
            channel.Targets.UnionWith(planner.Targets(unit));
            channel.References++;
            return channel;
        }
    }

    /// <summary>释放最后一个逻辑会话才关闭连接。</summary>
    public void Release(ChannelScheduler channel, byte unit, ModbusPlanner planner)
    {
        lock (_gate)
        {
            channel.Targets.ExceptWith(planner.Targets(unit));
            if (--channel.References != 0) return;
            _channels.Remove(channel.Endpoint.Key);
            channel.Dispose();
        }
    }
}
