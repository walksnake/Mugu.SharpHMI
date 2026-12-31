using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Mugu.SharpHMI.TestFixtures.S7;

/// <summary>回环端只解析本站的单项报文，独立于客户端帧生成与地址解析。</summary>
public sealed class S7Station : IAsyncDisposable
{
    /// <summary>允许按独立设备实测数据复现单项拒绝及其畸形变体。</summary>
    public byte[] ReadError { get; init; } = [5,0,0,0];
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private int _writes;
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public byte[] Db { get; } = new byte[4096];
    public byte[] Memory { get; } = new byte[4096];
    public ushort Pdu { get; init; } = 240;
    public bool MismatchWrite { get; set; }
    public bool DropNextWriteResponse { get; set; }
    public bool SplitResponse { get; set; }
    public int WriteCount => Volatile.Read(ref _writes);
    public List<byte[]> Requests { get; } = [];
    public ushort Level
    {
        get => BinaryPrimitives.ReadUInt16BigEndian(Db.AsSpan(2));
        set => BinaryPrimitives.WriteUInt16BigEndian(Db.AsSpan(2), value);
    }
    public ushort Limit
    {
        get => BinaryPrimitives.ReadUInt16BigEndian(Db.AsSpan(4));
        set => BinaryPrimitives.WriteUInt16BigEndian(Db.AsSpan(4), value);
    }

    /// <summary>使用系统分配的临时端口，允许并行验收。</summary>
    public S7Station()
    {
        _listener.Start();
        _worker = RunAsync(_stop.Token);
    }

    /// <summary>测试只需一个活动会话，断线重连时继续使用同一片内存。</summary>
    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            using var socket = await _listener.AcceptTcpClientAsync(token);
            try { await ServeAsync(socket.GetStream(),token); }
            catch (IOException ex) { System.Diagnostics.Trace.TraceInformation("模拟 S7 连接已结束 {0}",ex.Message); }
        }
    }

    /// <summary>可在协议数据中间切开 COTP，强制客户端拼接。</summary>
    private async Task ServeAsync(NetworkStream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        while (await stream.ReadAtLeastAsync(header,4,false,token) == 4)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
            if (length is < 18 or > 1028 || header[0] != 3) throw new IOException("TPKT 无效");
            var request = new byte[length];
            header.CopyTo(request,0);
            await stream.ReadExactlyAsync(request.AsMemory(4),token);
            if (Requests.Count < 64) Requests.Add(request);
            var response = Reply(request);
            if (response == null) return;
            if (SplitResponse && response[5] == 0xf0)
            {
                await stream.WriteAsync((byte[])[3,0,0,11,2,240,0,..response[7..11]], token);
                response = [3,0,0,0,2,240,128,..response[11..]];
            }
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2), (ushort)response.Length);
            await stream.WriteAsync(response,token);
        }
    }

    /// <summary>协商与操作回执分别生成，拒绝超限读取。</summary>
    private byte[]? Reply(byte[] job)
    {
        if (job[5] == 0xe0) return [3,0,0,0,17,208,job[8],job[9],0,2,0,193,2,1,0,194,2,1,1,192,1,10];
        byte op = job[17];
        if (op == 240) return [3,0,0,0,2,240,128,50,3,0,0,job[11],job[12],0,8,0,0,0,0,240,0,0,1,0,1,(byte)(Pdu>>8),(byte)Pdu];
        if (job.Length < 31 || job[18]!=1 || job[19]!=18 || job[21]!=16 || op is not (4 or 5))
            throw new IOException("仅接受 S7ANY 单项");
        byte[] data = Access(job,op);
        if (op == 5 && DropNextWriteResponse) { DropNextWriteResponse = false; return null; }
        byte id = (byte)(job[12] + (op == 5 && MismatchWrite ? 1 : 0));
        return [3,0,0,0,2,240,128,50,3,0,0,job[11],id,0,2,(byte)(data.Length>>8),(byte)data.Length,0,0,op,1,..data];
    }

    /// <summary>仅开放 DB1 与标志区，位写必须保留其他位。</summary>
    private byte[] Access(byte[] job, byte op)
    {
        int size = job[23]*256+job[24];
        int bit = (job[28]<<16) | (job[29]<<8) | job[30];
        int start = bit / 8;
        var buffer = job[27] switch { 131 => Memory, 132 when job[25]==0 && job[26]==1 => Db, _ => null };
        if (buffer == null || start+size > buffer.Length || size+18 > Pdu)
            return op == 4 ? ReadError : [5];
        if (op == 4) return [255,4,(byte)(size>>5),(byte)(size*8),..buffer[start..(start+size)]];
        if (job.Length!=35+size) throw new IOException("写入长度错误");
        if (job[22]==1 && job[32]==3 && job[34]==1)
        {
            int mask = 1 << (bit%8);
            buffer[start] = (byte)((buffer[start]&~mask) | (job[35]==1 ? mask : 0));
        }
        else if (job[22]==2 && job[32]==4) job.AsSpan(35).CopyTo(buffer.AsSpan(start));
        else return [7];
        Interlocked.Increment(ref _writes);
        return [255];
    }

    /// <summary>中断在途请求和等待中的接入，其他错误交给验收方。</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        // 先让带取消令牌的 Accept 退出，避免 Stop 并发释放仍在等待的套接字。
        try { await _worker; }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
        finally { _listener.Stop(); _stop.Dispose(); }
    }
}
