using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Mugu.SharpHMI.TestFixtures.TwinCatAds;

/// <summary>模拟站独立处理本机 Router 注册和 ADS 命令，不引用被测驱动或 SDK。</summary>
public sealed class AdsStation : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<int, AdsPeer> _peers = [];
    private readonly ConcurrentDictionary<string, PlcVariable> _symbols = new(StringComparer.OrdinalIgnoreCase);
    private readonly Task _serve;
    private int _next;
    private int _version = 1;
    private int _dropped;
    private int _writes;
    private int _sumReads;
    private int _verifies;
    private int _releases;
    private int _removes;
    private volatile bool _online = true;
    public int WriteCount => Volatile.Read(ref _writes);
    public int BatchCount => Volatile.Read(ref _sumReads);
    public int VerifyCount => Volatile.Read(ref _verifies);
    public int ReleaseCount => Volatile.Read(ref _releases);
    public int RemoveCount => Volatile.Read(ref _removes);
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public byte Version => unchecked((byte)Volatile.Read(ref _version));
    public bool Running { get; set; } = true;
    public bool DropNextWriteResponse { get => _dropped != 0; set => Interlocked.Exchange(ref _dropped, value ? 1 : 0); }
    public string? RejectRead { get; set; }
    public uint SumError { get; set; }
    public bool RejectWrites { get; set; }
    public bool IgnoreLayoutVersion { get; set; }
    public ushort Level { get => ReadNumber("GVL.Level"); set => SetNumber("GVL.Level", value); }
    public ushort Limit { get => ReadNumber("GVL.Limit"); set => SetNumber("GVL.Limit", value); }
    public bool Online
    {
        get => _online;
        set
        {
            _online = value;
            if (!value) foreach (var peer in _peers.Values) peer.Disconnect();
        }
    }

    /// <summary>独立端口避免多组集成测试抢占已配置的现场 Router。</summary>
    private AdsStation()
    {
        _symbols["GVL.Level"] = new("UINT", 18, [0xE5, 0x01], false);
        _symbols["GVL.Limit"] = new("UINT", 18, [0x20, 0x03], false);
        _listener.Start();
        _serve = ServeAsync(_stop.Token);
    }

    /// <summary>监听完成后才向调用方暴露设备。</summary>
    public static Task<AdsStation> StartAsync() => Task.FromResult(new AdsStation());

    /// <summary>只设置连接相关选项，保留示例的点表、采集模式和写入许可。</summary>
    public void Configure(Device device)
    {
        SetOption(device, "NetId", "1.2.3.4.1.1");
        SetOption(device, "AmsPort", "851");
        SetOption(device, "LoopbackRouterPort", Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!device.Options.Any(x => x.Key == "Acquisition")) SetOption(device, "Acquisition", "Notify");
    }

    /// <summary>允许宿主预置示意地址并在启动时替换为动态回环地址。</summary>
    private static void SetOption(Device device, string name, string value)
    {
        var existing = device.Options.SingleOrDefault(x => x.Key == name);
        if (existing != null) existing.Value = value;
        else device.Options.Add(new() { Key = name, Value = value });
    }

    /// <summary>模拟下载后类型或地址变化，旧句柄即时失效。</summary>
    public void Define(string path, string typeName, uint typeCode, byte[] raw, bool readOnly = false)
    {
        _symbols[path] = new(typeName, typeCode, [.. raw], readOnly);
        Interlocked.Increment(ref _version);
    }

    /// <summary>直接读取模拟设备的字节，供独立断言。</summary>
    public byte[] Bytes(string path) => [.. _symbols[path].Data];

    /// <summary>允许测试构造同一时刻多字段变化和通知延迟。</summary>
    public void SetNumber(string path, ushort value, DateTimeOffset? timestamp = null)
    {
        var bytes = new byte[2];
        WriteUInt16LittleEndian(bytes, value);
        Change(path, bytes, timestamp ?? DateTimeOffset.UtcNow);
    }

    /// <summary>读取受控模拟值，不经客户端缓存。</summary>
    private ushort ReadNumber(string path) => ReadUInt16LittleEndian(_symbols[path].Data);

    /// <summary>直接从设备符号表取元数据。</summary>
    internal PlcVariable? Variable(string name) => _symbols.GetValueOrDefault(name);

    /// <summary>写入会先改变 PLC 变量，再决定是否丢弃应答。</summary>
    internal bool Write(string name, byte[] data)
    {
        Interlocked.Increment(ref _writes);
        Change(name, data, DateTimeOffset.UtcNow);
        return Interlocked.Exchange(ref _dropped, 0) != 0;
    }

    /// <summary>仅变量改变时产生 OnChange 通知，多个连接维护独立句柄。</summary>
    private void Change(string name, byte[] data, DateTimeOffset time)
    {
        var before = _symbols[name];
        if (before.Data.AsSpan().SequenceEqual(data)) return;
        _symbols[name] = before with { Data = data };
        foreach (var peer in _peers.Values) peer.Notify(name, data, time);
    }

    /// <summary>分离回读、批读和主动清理的计数证据。</summary>
    internal void Count(uint group)
    {
        switch (group)
        {
            case 0xF080: Interlocked.Increment(ref _sumReads); break;
            case 0xF005: Interlocked.Increment(ref _verifies); break;
            case 0xF006: Interlocked.Increment(ref _releases); break;
            case 7: Interlocked.Increment(ref _removes); break;
        }
    }

    /// <summary>独立处理每个客户端，关闭时等待所有用户态会话退出。</summary>
    private async Task ServeAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var tcp = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                if (!_online) { tcp.Dispose(); continue; }
                int id = ++_next;
                var peer = new AdsPeer(this, tcp, id);
                _peers[id] = peer;
                peer.Start(token, () => _peers.TryRemove(id, out _));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (SocketException) when (token.IsCancellationRequested) { return; }
    }

    /// <summary>只停止当前实例的回环监听，避免影响宿主设备。</summary>
    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _listener.Stop();
        await _serve.ConfigureAwait(false);
        await Task.WhenAll(_peers.Values.Select(x => x.Completion)).ConfigureAwait(false);
        _stop.Dispose();
    }
}

/// <summary>独立的 PLC 符号模型，包含设备自身的原始数据和访问限制。</summary>
internal sealed record PlcVariable(string TypeName, uint TypeCode, byte[] Data, bool ReadOnly);
