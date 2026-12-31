using System.Buffers.Binary;
using System.Net.Sockets;

namespace Mugu.SharpHMI.Modbus.Transport;

/// <summary>连接按需建立，报文按 MBAP 声明长度读取，事务号按通道递增。</summary>
internal class TcpTransport(Endpoint endpoint) : IModbusTransport
{
    private TcpClient? _client;
    private ushort _transaction;

    /// <summary>连接失败时尚未发出写命令。区分此前置失败与发送后丢失回执。</summary>
    public async Task<byte[]> ExchangeAsync(byte unit, byte[] request, int timeout, CancellationToken token)
    {
        if (_client == null)
        {
            _client = new TcpClient { NoDelay = true };
            try { await _client.ConnectAsync(endpoint.Host, endpoint.Port, token).ConfigureAwait(false); }
            catch (Exception ex) when (request[0] > 4 && ex is SocketException or OperationCanceledException)
            {
                throw new DriverRejectedException($"连接未完成，写请求尚未发送。{ex.Message}");
            }
        }
        return await TransferAsync(_client.GetStream(), unit, request, token).ConfigureAwait(false);
    }

    /// <summary>处理半包和事务校验，错误报文使上层丢弃整个连接。</summary>
    protected virtual async Task<byte[]> TransferAsync(Stream stream, byte unit, byte[] request, CancellationToken token)
    {
        ushort transaction = unchecked(++_transaction);
        byte[] frame = new byte[7 + request.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, transaction);
        frame[5] = (byte)(request.Length + 1);
        frame[6] = unit;
        request.CopyTo(frame, 7);
        await stream.WriteAsync(frame, token).ConfigureAwait(false);
        await stream.ReadExactlyAsync(frame.AsMemory(0, 7), token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(4)) - 1;
        if (BinaryPrimitives.ReadUInt16BigEndian(frame) != transaction || frame[2] != 0 ||
            frame[3] != 0 || frame[6] != unit || size is < 2 or > 253)
            throw new InvalidDataException("MBAP 事务号、协议号、长度或站号不匹配。");
        byte[] reply = new byte[size];
        await stream.ReadExactlyAsync(reply, token).ConfigureAwait(false);
        return reply;
    }

    /// <summary>异常后放弃旧会话，不在同一次请求上重建。</summary>
    public void Dispose()
    {
        _client?.Dispose();
        _client = null;
    }
}
