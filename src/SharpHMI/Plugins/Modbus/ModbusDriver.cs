using Mugu.SharpHMI.Modbus.Transport;

namespace Mugu.SharpHMI.Modbus;

/// <summary>一个逻辑会话使用一个固定站号，完整批次读取成功后才发布。</summary>
public sealed class ModbusDriver : IPointDriver
{
    private readonly ChannelPool _pool;
    private readonly ChannelScheduler _channel;
    private readonly ModbusPlanner _planner;
    private readonly byte _unit;
    private readonly int _timeout;
    private readonly CancellationTokenSource _lifetime = new();
    private int _disposed;

    /// <summary>每帧取得通道后开始计时，慢站不能占用其他站的超时预算。</summary>
    public bool OwnsTimeout => true;

    /// <summary>通道由供应者管理，站点从不直接关闭其他站的串口。</summary>
    internal ModbusDriver(ChannelPool pool, ChannelScheduler channel, ModbusPlanner planner, byte unit, int timeout)
    {
        _pool = pool;
        _channel = channel;
        _planner = planner;
        _unit = unit;
        _timeout = timeout;
    }

    /// <summary>每帧释放一次通道，允许其他站在大型点表轮询期间取得访问权。</summary>
    public async Task<IReadOnlyDictionary<string, object>> ReadAsync(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, token);
        linked.Token.ThrowIfCancellationRequested();
        Dictionary<string, object> result = [];
        foreach (var block in _planner.Reads)
        {
            var response = await _channel.ExchangeAsync(_unit, block.Request, _timeout, linked.Token).ConfigureAwait(false);
            foreach (var point in block.Members)
                result.Add(point.Id, point.Decode(block.Start, response.AsSpan(2)));
        }
        return result;
    }

    /// <summary>单点多字同样只产生一次网络请求。</summary>
    public Task WriteAsync(Tag tag, object value, CancellationToken token)
        => WriteBatchAsync([(tag, value)], token);

    /// <summary>显式批写在一次报文中完成，无试写、拆分或自动重放。</summary>
    public async Task WriteBatchAsync(IReadOnlyList<(Tag Tag, object Value)> points, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, token);
        byte[] request = _planner.Write(points);
        await _channel.ExchangeAsync(_unit, request, _timeout, linked.Token).ConfigureAwait(false);
    }

    /// <summary>最后一个站点退出时关闭物理连接。</summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;
        _lifetime.Cancel();
        _pool.Release(_channel, _unit, _planner);
        _lifetime.Dispose();
        return ValueTask.CompletedTask;
    }
}
