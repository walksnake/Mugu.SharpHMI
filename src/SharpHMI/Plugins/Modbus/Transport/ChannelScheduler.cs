namespace Mugu.SharpHMI.Modbus.Transport;

/// <summary>串口或网络通道一问一答，协议验证通过后才交给下一位等待者。</summary>
internal sealed class ChannelScheduler(Endpoint endpoint) : IDisposable
{
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly CancellationTokenSource _closed = new();
    private readonly IModbusTransport _transport = endpoint.Mode switch
    {
        "ModbusTcp" => new TcpTransport(endpoint),
        "ModbusRtuOverTcp" => new RtuOverTcpTransport(endpoint),
        _ => new RtuTransport(endpoint)
    };
    public Endpoint Endpoint { get; } = endpoint;
    public int References { get; set; }
    internal HashSet<(byte Unit, byte Area, int Offset)> Targets { get; } = [];

    /// <summary>取得物理通道后再开始站点超时，其他站排队不会消耗本次通信预算。</summary>
    public async Task<byte[]> ExchangeAsync(byte unit, byte[] request, int timeout, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token, _closed.Token);
        try { await _queue.WaitAsync(limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (request[0] > 4)
        {
            throw new DriverRejectedException("通道排队期间已取消，写请求未发送。");
        }
        try
        {
            limit.CancelAfter(timeout);
            var reply = await _transport.ExchangeAsync(unit, request, timeout, limit.Token).ConfigureAwait(false);
            ModbusPdu.Verify(request, reply);
            return reply;
        }
        catch (ModbusRejectedException) { throw; }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested && !_closed.IsCancellationRequested)
        {
            _transport.Dispose();
            throw new TimeoutException($"Modbus 站 {unit} 在 {timeout} ms 内没有收到有效应答。", ex);
        }
        catch
        {
            // 丢弃可疑字节和迟到响应，下一次独立请求才建立新连接。
            _transport.Dispose();
            throw;
        }
        finally { _queue.Release(); }
    }

    /// <summary>先取消等待和收发，等在途操作退出后释放物理通道。</summary>
    public void Dispose()
    {
        _closed.Cancel();
        _queue.Wait();
        try { _transport.Dispose(); }
        finally { _queue.Release(); _closed.Dispose(); }
    }
}

/// <summary>传输层只负责一帧收发，禁止对超时写请求重试。</summary>
internal interface IModbusTransport : IDisposable
{
    /// <summary>只返回去掉传输头和校验码的响应 PDU。</summary>
    Task<byte[]> ExchangeAsync(byte unit, byte[] request, int timeout, CancellationToken token);
}
