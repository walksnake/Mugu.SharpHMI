using System.Diagnostics;
using System.IO.Ports;

namespace Mugu.SharpHMI.Modbus.Transport;

/// <summary>物理串口使用有限超时的同步读写，隔离不支持取消的串口流实现。</summary>
internal sealed class RtuTransport(Endpoint endpoint) : IModbusTransport
{
    private SerialPort? _port;
    private long _lastByte = Stopwatch.GetTimestamp();

    /// <summary>保证总线静默期，即使前一帧异常退出也不能直接重发。</summary>
    public async Task<byte[]> ExchangeAsync(byte unit, byte[] request, int timeout, CancellationToken token)
    {
        try
        {
            await Task.Run(() => Prepare(timeout, token), token).ConfigureAwait(false);
            var remaining = TimeSpan.FromMilliseconds(endpoint.CharacterGap(true)) - Stopwatch.GetElapsedTime(_lastByte);
            if (remaining > TimeSpan.Zero)
                await Task.Delay((int)Math.Ceiling(remaining.TotalMilliseconds), token).ConfigureAwait(false);
        }
        catch (Exception ex) when (request[0] > 4)
        {
            throw new DriverRejectedException($"串口未就绪，写请求未发送。{ex.Message}");
        }
        try { return await Task.Run(() => Transfer(unit, request, timeout, token)).ConfigureAwait(false); }
        finally { _lastByte = Stopwatch.GetTimestamp(); }
    }

    /// <summary>打开端口时先清理残留字节，未完成的准备步骤可以安全取消。</summary>
    private void Prepare(int timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _port ??= new SerialPort(endpoint.Host, endpoint.Baud, endpoint.Parity, endpoint.Data, endpoint.Stop);
        if (!_port.IsOpen)
        {
            _port.Open();
            _lastByte = Stopwatch.GetTimestamp();
        }
        _port.DiscardInBuffer();
        _port.WriteTimeout = timeout;
    }

    /// <summary>只在串口准备就绪后发送一次，超时不自动重试。</summary>
    private byte[] Transfer(byte unit, byte[] request, int timeout, CancellationToken token)
    {
        var data = RtuPacket.Request(unit, request);
        if (token.IsCancellationRequested && request[0] > 4) throw new DriverRejectedException("已取消，串口写请求未发送。");
        token.ThrowIfCancellationRequested();
        _port!.Write(data, 0, data.Length);
        byte[] reply = new byte[256];
        _port.ReadTimeout = timeout;
        ReadTo(_port, reply, 0, 1, token);
        _port.ReadTimeout = Math.Min(timeout, endpoint.CharacterGap(false));
        ReadTo(_port, reply, 1, 3, token);
        int size = RtuPacket.Size(reply, unit, request[0]);
        ReadTo(_port, reply, 3, size, token);
        return RtuPacket.Payload(reply.AsSpan(0, size));
    }

    /// <summary>逐字节约束帧内超时，按操作系统毫秒精度向上取整。</summary>
    private static void ReadTo(SerialPort port, byte[] reply, int start, int end, CancellationToken token)
    {
        for (int at = start; at < end; at++)
        {
            token.ThrowIfCancellationRequested();
            int value = port.ReadByte();
            if (value < 0) throw new EndOfStreamException("串行通道中断。");
            reply[at] = (byte)value;
        }
    }

    /// <summary>故障后重建串口连接，保留帧间静默计时。</summary>
    public void Dispose()
    {
        _port?.Dispose();
        _port = null;
    }
}
