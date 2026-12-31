using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Channels;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Mugu.SharpHMI.TestFixtures.TwinCatAds;

/// <summary>实现独立的 AMS/TCP 分帧、Router 端口分配和设备主动通知。</summary>
internal sealed class AdsPeer(AdsStation station, TcpClient tcp, int number)
{
    private static readonly TraceSource Trace = new("SharpHMI.AdsFixture");
    private readonly Channel<byte[]> _outgoing = Channel.CreateBounded<byte[]>(2048);
    private readonly ConcurrentDictionary<uint, string> _subscriptions = [];
    private readonly AdsCommands _commands = new(station);
    private readonly byte[] _source = [5, 6, 7, 8, 1, 1, 0, 0];
    private readonly byte[] _target = [1, 2, 3, 4, 1, 1, 0x53, 3];
    private uint _next = 700;
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>在返回本地端口之前设置稳定的源身份。</summary>
    public void Start(CancellationToken token, Action finished)
    {
        WriteUInt16LittleEndian(_source.AsSpan(6), (ushort)(30000 + number % 10000));
        tcp.NoDelay = true;
        Completion = RunAsync(token, finished);
    }

    /// <summary>用于断线注入，读写循环收到异常后自行清理。</summary>
    public void Disconnect() => tcp.Dispose();

    /// <summary>客户端正常断开不会终止主监听。测试失败保留协议诊断。</summary>
    private async Task RunAsync(CancellationToken token, Action finished)
    {
        try
        {
            var stream = tcp.GetStream();
            var writer = SendAsync(stream, token);
            try { await ReceiveAsync(stream, token).ConfigureAwait(false); }
            finally
            {
                _outgoing.Writer.TryComplete();
                await writer.ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            Trace.TraceEvent(TraceEventType.Verbose, 0, e.Message);
        }
        finally
        {
            tcp.Dispose();
            finished();
        }
    }

    /// <summary>一个连接只有一个网络写者，避免主动通知与应答交叉。</summary>
    private async Task SendAsync(NetworkStream stream, CancellationToken token)
    {
        await foreach (var frame in _outgoing.Reader.ReadAllAsync(token).ConfigureAwait(false))
            await stream.WriteAsync(frame, token).ConfigureAwait(false);
    }

    /// <summary>先验证 TCP 长度，拒绝超大请求。</summary>
    private async Task ReceiveAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new byte[6];
        while (!token.IsCancellationRequested)
        {
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            int count = ReadInt32LittleEndian(header.AsSpan(2));
            if (count is < 0 or > 131072) throw new InvalidDataException("模拟 AMS 帧长度错误。");
            var body = new byte[count];
            await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
            ushort flag = ReadUInt16LittleEndian(header);
            if (flag == 1) return;
            var reply = flag == 0 ? Request(body) : Router(flag);
            if (reply == null) return;
            await _outgoing.Writer.WriteAsync(reply, token).ConfigureAwait(false);
        }
    }

    /// <summary>仅响应本机端口打开与本机标识查询，模拟器不提供任何路由转发。</summary>
    private byte[] Router(ushort flag) => flag switch
    {
        0x1000 => Pack(flag, _source),
        0x1002 => Pack(flag, _source[..6]),
        0x1003 => Pack(flag, [0]),
        _ => throw new InvalidDataException($"未知模拟路由服务 {flag:X}")
    };

    /// <summary>普通请求核对 AMS 地址、标志和数据长度，响应交换源目标并复制 InvokeId。</summary>
    private byte[]? Request(ReadOnlySpan<byte> body)
    {
        if (body.Length < 32 || !body[..8].SequenceEqual(_target) || !body[8..16].SequenceEqual(_source) ||
            ReadInt32LittleEndian(body[20..]) != body.Length - 32 || ReadUInt16LittleEndian(body[18..]) != 4)
            throw new InvalidDataException("AMS 请求头无效。");
        var command = ReadUInt16LittleEndian(body[16..]);
        var invoke = ReadUInt32LittleEndian(body[28..]);
        var data = body[32..];
        var reply = command switch
        {
            4 => new byte[] { 0, 0, 0, 0, (byte)(station.Running ? 5 : 6), 0, 0, 0 },
            6 => Subscribe(data),
            7 => Unsubscribe(data),
            _ => _commands.Reply(command, data)
        };
        return reply == null ? null : Frame(command, 5, invoke, reply);
    }

    /// <summary>为每次注册分配独立通知句柄。</summary>
    private byte[] Subscribe(ReadOnlySpan<byte> data)
    {
        var response = new byte[8];
        var path = _commands.Path(ReadUInt32LittleEndian(data[4..]));
        if (path == null || ReadUInt32LittleEndian(data) != 0xF005 || ReadUInt32LittleEndian(data[12..]) != 4)
            WriteUInt32LittleEndian(response, 0x713);
        else
        {
            _subscriptions[++_next] = path;
            WriteUInt32LittleEndian(response.AsSpan(4), _next);
        }
        return response;
    }

    /// <summary>显式注销可观察，断线后整个映射丢弃。</summary>
    private byte[] Unsubscribe(ReadOnlySpan<byte> data)
    {
        station.Count(7);
        return _subscriptions.TryRemove(ReadUInt32LittleEndian(data), out _) ? new byte[4] : [0x14, 0x07, 0, 0];
    }

    /// <summary>单个时间戳携带一条样本，时间为 UTC 文件时间。</summary>
    public void Notify(string name, byte[] data, DateTimeOffset timestamp)
    {
        foreach (var (subscription, path) in _subscriptions)
        {
            if (name != path) continue;
            var body = new byte[28 + data.Length];
            WriteInt32LittleEndian(body, body.Length - 4);
            WriteUInt32LittleEndian(body.AsSpan(4), 1);
            WriteInt64LittleEndian(body.AsSpan(8), timestamp.ToFileTime());
            WriteUInt32LittleEndian(body.AsSpan(16), 1);
            WriteUInt32LittleEndian(body.AsSpan(20), subscription);
            WriteInt32LittleEndian(body.AsSpan(24), data.Length);
            data.CopyTo(body, 28);
            if (!_outgoing.Writer.TryWrite(Frame(8, 4, 0, body))) Disconnect();
        }
    }

    /// <summary>构造模拟站发往已注册本地端口的 AMS 消息。</summary>
    private byte[] Frame(ushort command, ushort flags, uint invoke, byte[] payload)
    {
        var body = new byte[32 + payload.Length];
        _source.CopyTo(body, 0);
        _target.CopyTo(body, 8);
        WriteUInt16LittleEndian(body.AsSpan(16), command);
        WriteUInt16LittleEndian(body.AsSpan(18), flags);
        WriteInt32LittleEndian(body.AsSpan(20), payload.Length);
        WriteUInt32LittleEndian(body.AsSpan(28), invoke);
        payload.CopyTo(body, 32);
        return Pack(0, body);
    }

    /// <summary>包头长度只包含其后的 AMS 消息。</summary>
    private static byte[] Pack(ushort flag, byte[] data)
    {
        var frame = new byte[data.Length + 6];
        WriteUInt16LittleEndian(frame, flag);
        WriteInt32LittleEndian(frame.AsSpan(2), data.Length);
        data.CopyTo(frame, 6);
        return frame;
    }
}
