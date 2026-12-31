using System.Net.Sockets;
using S7.Net.Protocol;

namespace Mugu.SharpHMI.S7;

/// <summary>每个连接单笔在途。任何不确定的分帧或取消都会废弃整个连接。</summary>
internal sealed class S7Channel(Device device, TsapPair pair) : IDisposable
{
    private TcpClient? _client;
    private ushort _reference;
    internal long Epoch { get; private set; }
    internal int Limit { get; private set; } = 480;
    internal bool Connected => _client != null;

    /// <summary>先核对 COTP 和 S7 协商结果，才允许进入正常采集。</summary>
    internal async Task ConnectAsync(CancellationToken token)
    {
        if (_client != null) return;
        _client = new() { NoDelay = true };
        await _client.ConnectAsync(device.Host, device.Port, token).ConfigureAwait(false);
        var stream = _client.GetStream();
        await stream.WriteAsync(S7Frames.Connect(pair), token).ConfigureAwait(false);
        var cc = await ReadTpduAsync(stream, token).ConfigureAwait(false);
        if (cc.Length < 7 || cc[0] + 1 != cc.Length || cc[1] != 0xd0 || S7Frames.Word(cc,2) != 1)
            throw new IOException("COTP 连接确认无效");
        var id = ++_reference;
        var response = await ExchangeAsync(S7Frames.Setup(id), id, 0xf0, token).ConfigureAwait(false);
        int size = S7Frames.Word(response,18);
        if (size < 64 || response.Length != 20 || S7Frames.Word(response,14) == 0 || S7Frames.Word(response,16) == 0)
            throw new IOException("S7 协商参数无效");
        Limit = Math.Min(size,480);
        Epoch++;
    }

    /// <summary>连续字节按位长核对返回，单项拒绝不影响其他区段。</summary>
    internal async Task<(byte Code, byte[] Data)> ReadAsync(S7Point point, int count, CancellationToken token)
    {
        var id = ++_reference;
        var pdu = await ExchangeAsync(S7Frames.Request(id,point,count), id, 4, token).ConfigureAwait(false);
        if (pdu.Length < 18) throw new IOException("S7 读应答缺少数据项");
        if (pdu[14] != 0xff)
        {
            // Snap7 对越界和缺失 DB 返回四字节错误项，末两字节为 0004，没有值负载。
            bool snap7Error = pdu.AsSpan(14) is [0x05 or 0x0a, 0, 0, 4];
            if (pdu.Length != 18 || (!snap7Error && S7Frames.Word(pdu,16) != 0))
                throw new IOException("S7 错误项长度不符");
            return (pdu[14], []);
        }
        if (pdu[15] != 4 || S7Frames.Word(pdu,16) != count*8 || pdu.Length != count+18)
            throw new IOException("S7 读应答传输类型或位长错误");
        return (0xff, pdu[18..]);
    }

    /// <summary>只有匹配的单项响应可以确认本次写入。</summary>
    internal async Task<byte> WriteAsync(S7Point point, byte[] data, CancellationToken token)
    {
        var id = ++_reference;
        var request = S7Frames.Request(id,point,data.Length,data);
        var pdu = await ExchangeAsync(request, id, 5, token).ConfigureAwait(false);
        if (pdu.Length != 15) throw new IOException("S7 写应答长度错误");
        return pdu[14];
    }

    /// <summary>逐段消费至 EOT，拒绝超过协商限制的响应。</summary>
    private async Task<byte[]> ExchangeAsync(byte[] request, ushort id, byte function, CancellationToken token)
    {
        var stream = _client!.GetStream();
        await stream.WriteAsync(request, token).ConfigureAwait(false);
        using var payload = new MemoryStream();
        while (true)
        {
            byte[] part = await ReadTpduAsync(stream,token).ConfigureAwait(false);
            if (part.Length < 4 || part[0] != 2 || part[1] != 0xf0 || payload.Length + part.Length - 3 > Limit)
                throw new IOException("无效或过长的 S7 数据段");
            payload.Write(part,3,part.Length-3);
            if ((part[2] & 0x80) != 0) break;
        }
        var bytes = payload.ToArray();
        S7Frames.Check(bytes,id,function);
        return bytes;
    }

    /// <summary>TCP 读不保证一次返回整帧，先限制长度再分配。</summary>
    private static async Task<byte[]> ReadTpduAsync(NetworkStream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        int length = S7Frames.Word(header,2);
        if (header[0] != 3 || header[1] != 0 || length is < 7 or > 1028) throw new IOException("TPKT 帧头无效");
        var bytes = new byte[length-4];
        await stream.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
        return bytes;
    }

    /// <summary>取消后不允许沿用残留回包。</summary>
    public void Dispose()
    {
        if (_client == null) return;
        _client.Dispose();
        _client = null;
        Epoch++;
    }
}
