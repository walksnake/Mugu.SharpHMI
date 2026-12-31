using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Mugu.SharpHMI.TestFixtures.MelsecFins;

/// <summary>独立解析 MC 3E、4E 二进制请求，仅在系统分配的本机端口模拟设备。</summary>
public sealed class MitsubishiSlave : FixtureStation, IAsyncDisposable, IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentDictionary<TcpClient, Task> _sessions = new();
    private readonly Task _accept;
    private int _disposed;
    public StationTable<bool> Bits { get; } = new();
    public StationTable<bool> Inputs { get; } = new();
    public StationTable<bool> Outputs { get; } = new();
    public Action<long, int>? AfterWordWrite { get; set; }

    /// <summary>构造后即可读取 Port 并配置被测客户端。</summary>
    public MitsubishiSlave()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accept = ListenAsync(Stop.Token);
    }

    /// <summary>同时接纳多台逻辑站以复验路由和通信隔离。</summary>
    private async Task ListenAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                if (!Online) { client.Dispose(); continue; }
                var run = ServeAsync(client, token);
                _sessions[client] = run;
                _ = RemoveAsync(client, run);
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested)
        {
            Log.TraceEvent(TraceEventType.Verbose, 1, ex.Message);
        }
    }

    /// <summary>登记后才移除已结束的会话。</summary>
    private async Task RemoveAsync(TcpClient client, Task run)
    {
        try { await run.ConfigureAwait(false); }
        finally { _sessions.TryRemove(client, out _); }
    }

    /// <summary>在一个连接上允许多次顺序读写，分包收齐后再处理。</summary>
    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            using var stream = client.GetStream();
            while (Online && !token.IsCancellationRequested)
            {
                var packet = await ReceiveAsync(stream, token).ConfigureAwait(false);
                if (!Online) break;
                await ReplyAsync(stream, packet, token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or SocketException or
                                   OperationCanceledException or InvalidDataException)
        {
            Log.TraceEvent(TraceEventType.Verbose, 2, ex.Message);
        }
        finally { client.Dispose(); }
    }

    /// <summary>独立推导帧头长度，拒绝 ASCII 和其它变体。</summary>
    private static async Task<byte[]> ReceiveAsync(Stream stream, CancellationToken token)
    {
        byte[] prefix = new byte[2];
        await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        if (prefix[1] != 0 || prefix[0] is not (0x50 or 0x54)) throw new InvalidDataException("不是 MC 二进制请求。");
        byte[] header = new byte[prefix[0] == 0x50 ? 9 : 13];
        prefix.CopyTo(header, 0);
        await stream.ReadExactlyAsync(header.AsMemory(2), token).ConfigureAwait(false);
        int size = header[^2] | (header[^1] << 8);
        if (size is < 12 or > 1934) throw new InvalidDataException("MC 请求长度不符合设计范围。");
        byte[] body = new byte[size];
        await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
        return [.. header, .. body];
    }

    /// <summary>处理之后再丢失应答，用于验证客户端不会补发。</summary>
    private async Task ReplyAsync(Stream stream, byte[] frame, CancellationToken token)
    {
        int head = frame[0] == 0x50 ? 9 : 13;
        var fault = Capture(frame, frame[head + 3] == 0x14);
        var body = fault switch
        {
            FixtureFault.Reject => new byte[] { 0x51, 0xc0 },
            FixtureFault.Uncertain => new byte[] { 0x01, 0xd0 },
            _ => Execute(frame.AsSpan(head))
        };
        if (fault == FixtureFault.Drop) return;
        var reply = frame[..head];
        reply[0] |= 0x80;
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(head - 2), (ushort)body.Length);
        if (fault == FixtureFault.WrongRoute) reply[head - 7]++;
        if (fault == FixtureFault.WrongSequence) reply[2]++;
        if (fault == FixtureFault.Reserved) reply[4]++;
        if (fault == FixtureFault.BadLength) reply[head - 1] = 0xff;
        if (fault == FixtureFault.BadData) body[^1] = 0x22;
        byte[] response = [.. reply, .. body];
        LastResponse = response;
        int first = fault == FixtureFault.Split ? 3 : 0;
        if (first > 0) await stream.WriteAsync(response.AsMemory(0, first), token).ConfigureAwait(false);
        await stream.WriteAsync(response.AsMemory(first), token).ConfigureAwait(false);
    }

    /// <summary>通过命令和子命令选择长短设备号与位字单位。</summary>
    private byte[] Execute(ReadOnlySpan<byte> data)
    {
        if (data[2] != 1 || data[3] is not (4 or 20) || data[4] > 3 || data[5] != 0) return [0x59, 0xc0];
        bool extended = data[4] >= 2;
        bool writing = data[3] == 20;
        int header = extended ? 14 : 12;
        if (data.Length < header || extended && data[11] != 0) return [0x5b, 0xc0];
        long start = data[6] + data[7] * 256L + data[8] * 65536L + (extended ? data[9] * 16777216L : 0);
        byte code = data[extended ? 10 : 9];
        int count = data[header - 2] + data[header - 1] * 256;
        bool bits = (data[4] & 1) != 0;
        int length = bits ? (count + 1) / 2 : count * 2;
        if (count < 1 || count > (bits ? 3584 : 960) || data.Length != header + (writing ? length : 0))
            return [0x51, 0xc0];
        byte[] reply = new byte[writing ? 2 : length + 2];
        if (bits) return AccessBits(code, start, count, data[header..], reply);
        if (code != 0xa8) return [0x56, 0xc0];
        for (int i = 0; i < count; i++)
        {
            if (writing) Words[start + i] = BinaryPrimitives.ReadUInt16LittleEndian(data[(header + 2 * i)..]);
            else BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(2 + i * 2), Words[start + i]);
        }
        if (writing) AfterWordWrite?.Invoke(start, count);
        return reply;
    }

    /// <summary>独立按半字节封装离散设备，奇数个点最后补零。</summary>
    private byte[] AccessBits(byte code, long start, int count, ReadOnlySpan<byte> data, byte[] reply)
    {
        var table = code switch { 0x90 => Bits, 0x9c => Inputs, 0x9d => Outputs, _ => null };
        if (table == null || !data.IsEmpty && code == 0x9c) return [0x56, 0xc0];
        for (int i = 0; i < count; i++)
        {
            int shift = i % 2 == 0 ? 4 : 0;
            if (!data.IsEmpty) table[start + i] = ((data[i / 2] >> shift) & 15) == 1;
            else if (table[start + i]) reply[2 + i / 2] |= (byte)(1 << shift);
        }
        return reply;
    }

    /// <summary>主动断站时立即中断所有已接受的连接。</summary>
    protected override void Disconnect()
    {
        foreach (var client in _sessions.Keys) client.Dispose();
    }

    /// <summary>支持同步宿主。</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>监听循环完全退出后再清理最后一个逻辑站。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await Stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        await _accept.ConfigureAwait(false);
        Disconnect();
        await Task.WhenAll(_sessions.Values).ConfigureAwait(false);
        Stop.Dispose();
        Log.Close();
    }
}
