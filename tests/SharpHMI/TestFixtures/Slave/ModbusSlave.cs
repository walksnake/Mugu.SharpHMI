using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Mugu.SharpHMI.Slave;

/// <summary>仅在本机回环端口运行，示例启动时不会接入真实设备或开放外网监听。</summary>
public sealed class ModbusSlave : IDisposable
{
    private readonly TcpListener _server;
    private readonly ConcurrentDictionary<byte, SlaveMemory> _units = new();
    private readonly ConcurrentDictionary<TcpClient, Task> _clients = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TraceSource _diagnostic = new("SharpHMI.Slave");
    private readonly SlaveMemory _station;
    private readonly Task _listener;
    private readonly bool _rtu;
    private volatile bool _online = true;
    private int _disposed, _dropWrite, _nextFault, _reads, _writes, _connections;
    private byte[] _last = [];

    /// <summary>允许用系统分配的临时端口并行运行多个独立站。</summary>
    public ModbusSlave(byte unitId = 1, int port = 0, bool rtu = false)
    {
        _rtu = rtu;
        _station = AddUnit(unitId);
        _server = new(IPAddress.Loopback, port);
        _server.Start();
        Port = ((IPEndPoint)_server.LocalEndpoint).Port;
        _listener = AcceptAsync(_stop.Token);
    }

    public int Port { get; }
    public SlaveTable<bool> Coils => _station.Coils;
    public SlaveTable<bool> Discretes => _station.Discretes;
    public SlaveTable<ushort> Inputs => _station.Inputs;
    public SlaveTable<ushort> Holdings => _station.Holdings;
    public int ReadCount => Volatile.Read(ref _reads);
    public int WriteCount => Volatile.Read(ref _writes);
    public int ConnectionCount => Volatile.Read(ref _connections);
    public byte[] LastRequest => [.. Volatile.Read(ref _last)];

    /// <summary>断开现有连接，保留端口和寄存器，模拟链路恢复。</summary>
    public bool Online
    {
        get => _online;
        set
        {
            _online = value;
            if (!value) CloseClients();
        }
    }

    /// <summary>只丢弃下一条写回执，后台轮询不会消耗故障。</summary>
    public bool DropNextWriteResponse
    {
        get => Volatile.Read(ref _dropWrite) != 0;
        set => Volatile.Write(ref _dropWrite, value ? 1 : 0);
    }

    public SlaveFault NextFault
    {
        get => (SlaveFault)Volatile.Read(ref _nextFault);
        set => Volatile.Write(ref _nextFault, (int)value);
    }

    /// <summary>在同一网关下挂接不同站号，每站四个数据区互相独立。</summary>
    public SlaveMemory AddUnit(byte unit) => _units.GetOrAdd(unit, _ => new());

    /// <summary>每个连接单独循环，避免一条慢连接阻塞其他读请求。</summary>
    private async Task AcceptAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client = await _server.AcceptTcpClientAsync(token).ConfigureAwait(false);
                if (!_online) { client.Dispose(); continue; }
                Interlocked.Increment(ref _connections);
                Task serving = ServeAsync(client, token);
                _clients.TryAdd(client, serving);
                _ = RemoveAsync(client, serving);
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested)
        {
            _diagnostic.TraceEvent(TraceEventType.Verbose, 1, ex.Message);
        }
    }

    /// <summary>在任务登记后开始回收，防止极速断线残留连接。</summary>
    private async Task RemoveAsync(TcpClient client, Task serving)
    {
        try { await serving.ConfigureAwait(false); }
        finally { _clients.TryRemove(client, out _); }
    }

    /// <summary>每次收到完整请求再应用一次性故障。</summary>
    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            while (_online && !token.IsCancellationRequested)
            {
                var frame = await SlaveFrames.ReceiveAsync(stream, _rtu, token).ConfigureAwait(false);
                if (!await HandleAsync(stream, frame, token).ConfigureAwait(false)) return;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException
                                  or InvalidDataException or InvalidOperationException)
        {
            _diagnostic.TraceEvent(TraceEventType.Verbose, 2, ex.Message);
        }
        finally { client.Dispose(); }
    }

    /// <summary>故障注入在单独的连接上处理，吞掉响应时仍保留真实执行结果。</summary>
    private async Task<bool> HandleAsync(Stream stream, SlaveFrames frame, CancellationToken token)
    {
        if (!_online) return false;
        Volatile.Write(ref _last, [.. frame.Data]);
        if (!_units.TryGetValue(frame.Unit, out var memory)) return true;
        var fault = (SlaveFault)Interlocked.Exchange(ref _nextFault, 0);
        byte code = frame.Data[0];
        bool writing = code is 5 or 6 or 15 or 16;
        if (fault == SlaveFault.Disconnect) return false;
        var data = fault == SlaveFault.RejectAddress ? SlaveMemory.Error(code, 2) : memory.Execute(frame.Data);
        if (writing) Interlocked.Increment(ref _writes);
        else Interlocked.Increment(ref _reads);
        if (writing && Interlocked.Exchange(ref _dropWrite, 0) != 0) return true;
        if (fault == SlaveFault.Drop) return true;
        var bytes = frame.Reply(data, fault);
        if (fault == SlaveFault.Split)
        {
            await stream.WriteAsync(bytes.AsMemory(0, 3), token).ConfigureAwait(false);
            await Task.Delay(5, token).ConfigureAwait(false);
            bytes = bytes[3..];
        }
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        return true;
    }

    /// <summary>强制终止现有会话，客户端需按重连策略恢复。</summary>
    private void CloseClients()
    {
        foreach (var client in _clients.Keys) client.Dispose();
    }

    /// <summary>关闭监听后再等待连接结束，避免测试间泄漏后台任务。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _server.Stop();
        _listener.GetAwaiter().GetResult();
        CloseClients();
        Task.WhenAll(_clients.Values).GetAwaiter().GetResult();
        _stop.Dispose();
        _diagnostic.Close();
    }
}
