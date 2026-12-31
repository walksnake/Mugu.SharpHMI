using System.Threading.Channels;
using Mugu.SharpHMI;

/// <summary>显式控制单调时间，不等待真实时钟跨越样本过期边界。</summary>
internal sealed class TestClock : TimeProvider
{
    private long _now = 1000;
    public override long TimestampFrequency => 1000;

    /// <summary>每个时间单位对应一毫秒，保留 0 为协议缺省时间。</summary>
    public override long GetTimestamp() => Interlocked.Read(ref _now);

    /// <summary>仅由测试工作流推进读写时间。</summary>
    internal long Advance(int milliseconds = 1) => Interlocked.Add(ref _now, milliseconds);

    /// <summary>保持墙上时钟与同一时钟源一致。</summary>
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(GetTimestamp());
}

/// <summary>用于验证静态配置与 JSON 冻结，仅向引擎交付本进程内的受控驱动。</summary>
internal sealed class StubProvider(ProtocolStub fixture, bool hasEndpoint = true) : IDriverProvider
{
    public bool? UsesHostPort => hasEndpoint;
    public Device? Captured { get; private set; }

    /// <summary>不会接管任何真实协议标识。</summary>
    public bool Supports(string driver) => driver == "Fixture";

    /// <summary>保留引擎传来的快照用于核对默认值和冻结边界。</summary>
    public IPointDriver Create(Device device)
    {
        Captured = device;
        return fixture;
    }
}

/// <summary>脚本驱动可以分开控制应答、主动回读、设备代次与每批质量。</summary>
internal sealed class ProtocolStub(TestClock clock) : IDetailedPointDriver
{
    private readonly Channel<Func<DriverBatch>> _reports = Channel.CreateUnbounded<Func<DriverBatch>>();
    private readonly Channel<ReadIntent> _requests = Channel.CreateUnbounded<ReadIntent>();
    private long _sequence;
    public long Epoch { get; set; } = 1;
    public string ChannelKey => "Fixture:local";
    public DriverWriteState WriteState { get; set; } = DriverWriteState.Acknowledged;
    public int Writes { get; private set; }
    public int Verifications { get; private set; }
    public Guid LastId { get; private set; }
    public long LastEpoch { get; private set; }
    public object? LastValue { get; private set; }
    public Func<string, DriverBatch>? Evidence { get; set; }

    /// <summary>使多站不同逻辑变量映射到同一物理区间。</summary>
    public string TargetKey(Tag tag) => tag.Address;

    /// <summary>模拟设备原生范围窄于逻辑类型，确认前即可拒绝。</summary>
    public void ValidateCandidate(Tag tag, object value)
    {
        if (value is (ushort)1001) throw new ArgumentOutOfRangeException(tag.Id);
    }

    /// <summary>普通轮询由测试步骤逐次解锁，主动回读走独立应答。</summary>
    public async Task<DriverBatch> AcquireAsync(ReadIntent intent, string? tagId, CancellationToken token)
    {
        if (intent == ReadIntent.Verify)
        {
            Verifications++;
            return Evidence?.Invoke(tagId!) ?? Batch(BatchKind.Delta, Current(tagId!, LastValue));
        }
        await _requests.Writer.WriteAsync(intent, token);
        return (await _reports.Reader.ReadAsync(token))();
    }

    /// <summary>用下一次取样请求确认上一批已在引擎完成处理，避免依赖 Thread.Sleep。</summary>
    public async Task<ReadIntent> WaitRequestAsync() =>
        await _requests.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));

    /// <summary>同一代次内仅递增标准序号。</summary>
    public DriverBatch Batch(BatchKind kind, params DriverSample[] samples) => new(Epoch, ++_sequence, kind, samples);

    /// <summary>构造完整基线，目标当前值就等于部分测试中的候选值。</summary>
    public DriverBatch Baseline() =>
        Batch(BatchKind.Full, Current("Level", (ushort)720), Current("Limit", (ushort)800));

    /// <summary>根据脚本决定何时向引擎发布，禁止驱动轮询时自行续期。</summary>
    public void Push(Func<DriverBatch> next)
    {
        if (!_reports.Writer.TryWrite(next)) throw new InvalidOperationException("测试报告队列已关闭。");
    }

    /// <summary>有效样本使用显式可比较的接收时间。</summary>
    public DriverSample Current(string id, object? value) => new(id, value, ObservedAt: clock.GetTimestamp());

    /// <summary>模拟驱动真实发送边界，记录确认票据号和预期会话。</summary>
    public Task<DriverWrite> WriteOnceAsync(Tag tag, object value, long expectedEpoch, Guid requestId, CancellationToken token)
    {
        clock.Advance(10);
        Writes++;
        LastId = requestId;
        LastEpoch = expectedEpoch;
        LastValue = value;
        return Task.FromResult(new DriverWrite(WriteState, "应答证据", "0x1234"));
    }

    /// <summary>明确结束所有等待方。</summary>
    public ValueTask DisposeAsync()
    {
        _reports.Writer.TryComplete();
        _requests.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}
