using System.Buffers.Binary;
using System.Net.Sockets;
using Mugu.SharpHMI.Native;

namespace Mugu.SharpHMI.Mitsubishi;

/// <summary>按站串行收发。3E 没有序号，任何不确定响应后均丢弃整个连接。</summary>
internal sealed class McWire(string host, int port, McFrame frame) : INativeWire
{
    private TcpClient? _client;
    private ushort _serial;

    /// <summary>只在读计划开始前连接，提交写命令时禁止重连。</summary>
    public async Task OpenAsync(CancellationToken token)
    {
        _client = new TcpClient { NoDelay = true };
        await _client.ConnectAsync(host, port, token).ConfigureAwait(false);
    }

    /// <summary>送出后仅接收一次完整应答，按结束码区分设备错误与数据负载。</summary>
    public async Task<NativeReply> ExchangeAsync(Block block, byte[]? write, CancellationToken token)
    {
        bool writing = write != null;
        if (writing && block.Bits) write![0] <<= 4;
        ushort serial = unchecked(++_serial);
        byte[] request = frame.Request(serial, block.Code, block.Bits, block.Start, block.Count, write);
        var stream = _client!.GetStream();
        await stream.WriteAsync(request, token).ConfigureAwait(false);
        byte[] header = new byte[frame.HeaderSize];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        byte[] data = new byte[frame.Size(header, serial)];
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        ushort status = BinaryPrimitives.ReadUInt16LittleEndian(data);
        if (status != 0) return new([], status, status is 0xc050 or 0xc051 or 0xc052 or 0xc056 or 0xc059 or 0xc05b);
        if (!writing && block.Bits) return new(McFrame.UnpackBits(data.AsSpan(2), block.Count));
        if (data.Length != (writing ? 2 : 2 + block.Count * 2))
            throw new InvalidDataException("三菱成功应答数据长度不符合本次请求。");
        return new(data[2..]);
    }

    /// <summary>断线后清理 TCP 缓冲区，防止无序号响应跨轮次污染。</summary>
    public void Close()
    {
        _client?.Dispose();
        _client = null;
    }

    /// <summary>应用关闭时归还 TCP 句柄。</summary>
    public void Dispose() => Close();
}
