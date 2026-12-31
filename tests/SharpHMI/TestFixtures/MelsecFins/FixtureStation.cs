using System.Collections.Concurrent;
using System.Diagnostics;

namespace Mugu.SharpHMI.TestFixtures.MelsecFins;

/// <summary>稀疏放置测试点，支持长规格设备号且无需申请巨大数组。</summary>
public sealed class StationTable<T> where T : struct
{
    private readonly ConcurrentDictionary<long, T> _data = new();

    public T this[long index]
    {
        get => _data.GetValueOrDefault(index);
        set => _data[index] = value;
    }
}

/// <summary>仅影响下次报文，供故障和恢复测试使用。</summary>
public enum FixtureFault
{
    None, Reject, Uncertain, WrongRoute, WrongSequence, WrongCommand, WrongOrigin, BadLength, BadData,
    Split, Drop, Duplicate, StaleThenGood, Reserved
}

/// <summary>独立验收站只共享故障入口和计数，不依赖客户端协议库。</summary>
public abstract class FixtureStation
{
    private int _drop, _next, _reads, _writes;
    private byte[] _last = [];
    private volatile bool _online = true;
    protected readonly TraceSource Log = new("SharpHMI.TestStation");
    protected readonly CancellationTokenSource Stop = new();
    public StationTable<ushort> Words { get; } = new();
    public int Port { get; protected init; }
    public int ReadCount => Volatile.Read(ref _reads);
    public int WriteCount => Volatile.Read(ref _writes);
    public byte[] LastRequest => Volatile.Read(ref _last);
    public byte[] LastResponse { get; protected set; } = [];
    public bool Online
    {
        get => _online;
        set
        {
            _online = value;
            if (!value) Disconnect();
        }
    }
    public bool DropNextWriteResponse
    {
        get => Volatile.Read(ref _drop) == 1;
        set => Volatile.Write(ref _drop, value ? 1 : 0);
    }
    public FixtureFault NextFault
    {
        get => (FixtureFault)Volatile.Read(ref _next);
        set => Volatile.Write(ref _next, (int)value);
    }

    /// <summary>从接收端记录实收报文，仅写请求能消耗丢回执标记。</summary>
    protected FixtureFault Capture(byte[] packet, bool write)
    {
        Volatile.Write(ref _last, packet);
        if (write) Interlocked.Increment(ref _writes);
        else Interlocked.Increment(ref _reads);
        if (write && Interlocked.Exchange(ref _drop, 0) == 1) return FixtureFault.Drop;
        return (FixtureFault)Interlocked.Exchange(ref _next, 0);
    }

    /// <summary>TCP 断站时断开现有连接，UDP 只需停止回答。</summary>
    protected virtual void Disconnect() { }
}
