using System.Net;
using Mugu.SharpHMI.Native;

namespace Mugu.SharpHMI.Fins;

/// <summary>逻辑站和 UDP 本地绑定生命周期分离，断站时保留 SID 隔离状态。</summary>
internal sealed class FinsWire(FinsPool pool, IPEndPoint local, IPEndPoint remote,
    FinsFrame frame, int guard, TimeProvider time) : INativeWire
{
    private FinsPort? _port;

    /// <summary>只有采集可以首次绑定网卡或在传输层故障后重建套接字。</summary>
    public Task OpenAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_port is { Failed: true }) Dispose();
        _port ??= pool.Open(local, time);
        return Task.CompletedTask;
    }

    /// <summary>写请求不自动续租通道，失效后必须由新读建立会话。</summary>
    public Task<NativeReply> ExchangeAsync(Block block, byte[]? write, CancellationToken token)
    {
        if (_port is not { Failed: false }) throw new DriverRejectedException("FINS 端口不可用，未发送。");
        return _port.ExchangeAsync(remote, frame, block, write, guard, token);
    }

    /// <summary>普通超时保留本地端口和迟到保护，实际套接字失败才释放。</summary>
    public void Close()
    {
        if (_port is { Failed: true }) Dispose();
    }

    /// <summary>逻辑站退出时归还本地端口。</summary>
    public void Dispose()
    {
        if (_port != null) pool.Release(local, _port);
        _port = null;
    }
}

/// <summary>每个提供者对同一网卡与本地端口使用一个收包循环。</summary>
internal sealed class FinsPool
{
    private readonly Lock _gate = new();
    private readonly Dictionary<IPEndPoint, FinsPort> _ports = [];

    /// <summary>按需绑定，启动配置校验阶段不打开网络。</summary>
    public FinsPort Open(IPEndPoint local, TimeProvider time)
    {
        lock (_gate)
        {
            if (!_ports.TryGetValue(local, out var port) || port.Failed)
                _ports[local] = port = new FinsPort(local, time);
            port.Count++;
            return port;
        }
    }

    /// <summary>其他站仍在使用的端口不会因单站退出被关闭。</summary>
    public void Release(IPEndPoint local, FinsPort port)
    {
        lock (_gate)
        {
            if (--port.Count > 0) return;
            if (_ports.GetValueOrDefault(local) == port) _ports.Remove(local);
            port.Dispose();
        }
    }
}
