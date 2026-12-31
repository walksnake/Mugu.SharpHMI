using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Operations;

/// <summary>仅运行通用驱动契约，不访问真实设备、协议 SDK 或网络。</summary>
internal static partial class Program
{
    /// <summary>任何一个不符合预期的状态都使独立测试进程失败。</summary>
    private static async Task Main()
    {
        await Create_InvalidOrMixedEndpoints_Rejects();
        await Create_ConflictingPhysicalWrites_Rejects();
        await Create_MutableOptions_FreezesFields();
        await Acquire_DeltaAndHeartbeat_PreservesAges();
        await Acquire_MissingOrUncertainPoint_PropagatesQuality();
        await Acquire_MetadataAndGap_PropagatesAndClears();
        await Acquire_StaleSequenceAndEpoch_DropsOldValues();
        await Submit_NewEpoch_RejectsOldPreview();
        await Submit_StaleIdenticalEvidence_DoesNotProveReadback();
        await Submit_ConfirmedEvidence_PreservesStatusAndCounts();
        await Submit_UnknownResult_RequiresExplicitReview();
        await Reconcile_RestoredAndWriteOnly_RequiresEvidence();
        await Reconcile_ExpiredOrChangedEpoch_RejectsSnapshot();
        Console.WriteLine("通过 · 端点、别名、配置冻结、漏项、质量、增量、保活、过期、代次、主动回读与未决核对");
    }

    /// <summary>脚本中的输入单位为百分比，实际设备接收乘十后的 UInt16。</summary>
    private static HmiSettings Settings(int interval = 5, int maxAge = 1000) => new()
    {
        Devices =
        {
            new Device
            {
                Id = "A", Driver = "Fixture", Host = "127.0.0.1", Port = 2121,
                PollIntervalMs = interval, TimeoutMs = 3000, AllowWrites = true,
                Options = { new() { Key = "Channel", Value = "Lab" } },
                Tags =
                {
                    new() { Id = "Level", Address = "M:0:16", MaxAgeMs = maxAge },
                    new() { Id = "Limit", Address = "M:16:16", Access = "ReadWrite", MaxAgeMs = maxAge,
                        Options = { new() { Key = "Layout", Value = "Native" } } }
                }
            }
        },
        Calculations = { new() { Id = "Delta", Args = "A.Limit,A.Level", Function = "Subtract" } },
        Actions = { new() { Id = "Apply", Target = "A.Limit", Function = "Multiply", Args = "$input,10" } }
    };

    /// <summary>通过公开引擎构造函数注入时钟、策略和假驱动，测试不需要访问内部实现。</summary>
    private static HmiEngine Engine(HmiSettings settings, StubProvider provider, TestClock clock, IWritePolicy? policy = null)
        => new(settings, [provider], [new Multiply(), new Subtract()], [new Write()],
            clock, NullLogger<HmiEngine>.Instance, policy);

    /// <summary>读测试逐步发送事件，写测试使用长调度间隔避免主动核对与下一轮采集抢锁。</summary>
    private static async Task<HmiEngine> StartAsync(TestClock clock, ProtocolStub stub, bool scripted = true,
        IWritePolicy? policy = null, bool writeOnly = false)
    {
        var settings = scripted ? Settings() : Settings(60000, 120000);
        if (writeOnly)
        {
            settings.Devices[0].Tags[1].Access = "WriteOnly";
            settings.Calculations.Clear();
        }
        var app = Engine(settings, new(stub), clock, policy);
        var baseline = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Changed += state => { if (state["A.Level"].IsGood) baseline.TrySetResult(); };
        app.Start();
        Check(await stub.WaitRequestAsync() == ReadIntent.Baseline);
        stub.Push(stub.Baseline);
        await baseline.Task.WaitAsync(TimeSpan.FromSeconds(3));
        if (scripted) Check(await stub.WaitRequestAsync() == ReadIntent.Poll);
        return app;
    }

    /// <summary>保留失败的表达式，便于命令行定位。</summary>
    private static void Check(bool condition, [CallerArgumentExpression("condition")] string? expression = null)
    {
        if (!condition) throw new InvalidOperationException("断言失败 · " + expression);
    }
}
