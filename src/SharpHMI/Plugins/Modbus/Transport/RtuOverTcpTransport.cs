namespace Mugu.SharpHMI.Modbus.Transport;

/// <summary>仅适用于透传网关，网络分包间隔不能当成串口帧间隔。</summary>
internal sealed class RtuOverTcpTransport(Endpoint endpoint) : TcpTransport(endpoint)
{
    /// <summary>从站号和功能码推导帧长，禁止混入 MBAP。</summary>
    protected override async Task<byte[]> TransferAsync(Stream stream, byte unit, byte[] request, CancellationToken token)
    {
        var frame = RtuPacket.Request(unit, request);
        await stream.WriteAsync(frame, token).ConfigureAwait(false);
        byte[] buffer = new byte[256];
        await stream.ReadExactlyAsync(buffer.AsMemory(0, 3), token).ConfigureAwait(false);
        int size = RtuPacket.Size(buffer, unit, request[0]);
        await stream.ReadExactlyAsync(buffer.AsMemory(3, size - 3), token).ConfigureAwait(false);
        return RtuPacket.Payload(buffer.AsSpan(0, size));
    }
}
