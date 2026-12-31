using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Mugu.SharpHMI.Native;

namespace Mugu.SharpHMI.Fins;

/// <summary>同一套接字上的多站请求按 SID 独立等待，超时只冻结该 SID，不阻塞其他站。</summary>
internal sealed class FinsPort : IDisposable
{
    private readonly Lock _gate = new();
    private readonly UdpClient _client;
    private readonly TimeProvider _time;
    private readonly Dictionary<byte, Pending> _pending = [];
    private readonly SidGuard _guard = new();
    private readonly Task _receive;
    private readonly CancellationTokenSource _stop = new();
    private readonly TraceSource _log = new("SharpHMI.Fins");
    private volatile bool _failed;
    public int Count { get; set; }
    public bool Failed => _failed;

    /// <summary>使用显式绑定地址，仅对发出请求的端点和匹配路由接收响应。</summary>
    public FinsPort(IPEndPoint local, TimeProvider time)
    {
        _time = time;
        _client = new UdpClient(local);
        _receive = ReceiveAsync(_stop.Token);
    }

    /// <summary>登记先于发送，回环响应早于 SendAsync 返回也不会遗漏。</summary>
    public async Task<NativeReply> ExchangeAsync(IPEndPoint remote, FinsFrame frame, Block block,
        byte[]? write, int guard, CancellationToken token)
    {
        var pending = new Pending(remote, frame, write != null);
        byte sid;
        lock (_gate)
        {
            if (Failed || token.IsCancellationRequested) throw new DriverRejectedException("FINS 请求未发送。");
            sid = _guard.Rent(_time);
            _pending.Add(sid, pending);
        }
        bool received = false;
        try
        {
            var packet = frame.Request(sid, block, write);
            await _client.SendAsync(packet, remote, token).ConfigureAwait(false);
            byte[] response = await pending.Arrival.Task.WaitAsync(token).ConfigureAwait(false);
            var reply = FinsFrame.Decode(response, block, write != null);
            received = true;
            return reply;
        }
        finally { Return(sid, received ? 0 : guard); }
    }

    /// <summary>注销和保护期同时生效，迟到回包不能唤醒新请求。</summary>
    private void Return(byte sid, int guard)
    {
        lock (_gate)
        {
            _pending.Remove(sid);
            _guard.Release(sid, guard, _time);
        }
    }

    /// <summary>无关来源、迟到报文及重复报文不推进请求状态。</summary>
    private async Task ReceiveAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult result;
                try { result = await _client.ReceiveAsync(token).ConfigureAwait(false); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                {
                    _log.TraceEvent(TraceEventType.Verbose, 1, ex.Message);
                    continue;
                }
                Dispatch(result);
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            _log.TraceEvent(token.IsCancellationRequested ? TraceEventType.Verbose : TraceEventType.Error, 2, ex.Message);
            _client.Dispose();
            lock (_gate)
                foreach (var pending in _pending.Values) pending.Arrival.TrySetException(ex);
        }
    }

    /// <summary>单个 SID 还要复核 UDP 源端点和返回帧身份。</summary>
    private void Dispatch(UdpReceiveResult result)
    {
        var bytes = result.Buffer;
        if (bytes.Length < 14) return;
        byte sid = bytes[9];
        lock (_gate)
        {
            if (!_pending.TryGetValue(sid, out var item) || !item.Remote.Equals(result.RemoteEndPoint)) return;
            if (item.Frame.Matches(bytes, sid, item.Write)) item.Arrival.TrySetResult(bytes);
        }
    }

    /// <summary>最后一个逻辑站退出后清理收包循环。</summary>
    public void Dispose()
    {
        _stop.Cancel();
        _client.Dispose();
        _receive.GetAwaiter().GetResult();
        _stop.Dispose();
        _log.Close();
    }

    /// <summary>延续异步运行，避免占用收包循环。</summary>
    private sealed record Pending(IPEndPoint Remote, FinsFrame Frame, bool Write)
    {
        public TaskCompletionSource<byte[]> Arrival { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

/// <summary>按 8 位服务号轮换，迟到保护只依赖单调时钟。</summary>
internal sealed class SidGuard
{
    private readonly bool[] _used = new bool[256];
    private readonly long[] _until = new long[256];
    private byte _next = 0x21;

    /// <summary>服务号全部占用时明确拒绝，绝不复用仍在途的序号。</summary>
    public byte Rent(TimeProvider time)
    {
        long now = time.GetTimestamp();
        for (int i = 0; i < 256; i++)
        {
            var sid = unchecked(_next++);
            if (_used[sid] || _until[sid] > now) continue;
            _used[sid] = true;
            return sid;
        }
        throw new DriverRejectedException("FINS SID 已耗尽，等待保护期后重新采集。");
    }

    /// <summary>超时服务号回绕后仍须等满保护期。</summary>
    public void Release(byte sid, int milliseconds, TimeProvider time)
    {
        _until[sid] = time.GetTimestamp() + (long)Math.Ceiling(milliseconds * (double)time.TimestampFrequency / 1000);
        _used[sid] = false;
    }
}
