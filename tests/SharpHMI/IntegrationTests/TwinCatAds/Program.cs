using Mugu.SharpHMI;
using Mugu.SharpHMI.TestFixtures.TwinCatAds;
using Mugu.SharpHMI.TwinCatAds;

/// <summary>只测试 TwinCAT ADS 插件与同进程独立回环端，不使用任何现场路由。</summary>
internal static partial class Program
{
    /// <summary>每例使用独立端口、SDK 会话及模拟符号表。</summary>
    private static async Task Main()
    {
        Configure_ConflictingSymbolsAndOptions_Rejects();
        Encode_TypedScalarsAndStrings_HasExactRepresentation();
        Drain_StaleAndOverflowingNotifications_FaultsOnlyCurrentSession();
        await Connect_OfficialSdk_RegistersReadsAndReleases();
        await Poll_BeckhoffSumHandleRead_ValidatesFixture();
        await Poll_IndependentItemErrorsAndLimits_IsolatesAndSplits();
        await Poll_UnsupportedSum_UsesSingleReadsOnlyForUnsupportedService();
        await Poll_StringsAndSignedNumbers_PreservesTypes();
        await Notify_ChangedAndQuietPoints_ReturnsDeltaOrHeartbeat();
        await Notify_QueueOverflow_ReportsGapAndReadsBaseline();
        await Acquire_ChangedLayout_InvalidatesOldWrite();
        await Acquire_InvalidHandle_RebindsAndRecovers();
        await Write_RestrictedAndInvalidValues_DoesNotApply();
        await Write_DroppedReply_UnknownAndNeverReplays();
        Console.WriteLine("通过 · ADS 官方客户端、独立回环 AMS 路由、符号类型、通知缺口、独立回读、代次、写入拒绝与丢应答恢复");
    }

    /// <summary>配置模板保留测试站的写入约束与原始点名。</summary>
    private static Device Configure(AdsStation station)
    {
        var device = new Device
        {
            Id = "Beckhoff", Driver = "TwinCatAds", TimeoutMs = 5000, AllowWrites = true,
            Tags =
            {
                new() { Id = "Level", Address = "GVL.Level" },
                new() { Id = "Limit", Address = "GVL.Limit", Access = "ReadWrite", Minimum = 1, Maximum = 1000 }
            }
        };
        station.Configure(device);
        return device;
    }

    /// <summary>仅通过公开契约启动 SDK 客户端。</summary>
    private static IDetailedPointDriver Create(Device device) =>
        (IDetailedPointDriver)new TwinCatAdsProvider().Create(device);

    /// <summary>调用者在失败时得到原始断言表达式。</summary>
    private static void Check(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))]
        string? reason = null)
    {
        if (!condition) throw new InvalidOperationException("断言失败 · " + reason);
    }

    /// <summary>按照读基线、写入和独立核对的实际顺序验证注册与释放。</summary>
    private static async Task Connect_OfficialSdk_RegistersReadsAndReleases()
    {
        await using var station = await AdsStation.StartAsync();
        var device = Configure(station);
        await using (var driver = Create(device))
        {
            var values = await driver.AcquireAsync(ReadIntent.Baseline, null, default);
            Check(values.Kind == BatchKind.Full && values.Samples.Count == 2 && values.Epoch > 0);
            Check(values.Samples[0].Value is ushort and 485 && values.Samples[1].Value is ushort and 800);
            var wrote = await driver.WriteOnceAsync(device.Tags[1], (ushort)855, values.Epoch, Guid.NewGuid(), default);
            Check(wrote.State == DriverWriteState.Acknowledged && station.WriteCount == 1);
            var read = await driver.AcquireAsync(ReadIntent.Verify, "Limit", default);
            Check(read.Samples.Single().Value is ushort and 855 && station.VerifyCount == 1);
        }
        Check(station.ReleaseCount == 2 && station.RemoveCount == 2);
    }
}
