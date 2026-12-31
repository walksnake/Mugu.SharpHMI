using Mugu.SharpHMI;
using Mugu.SharpHMI.TestFixtures.TwinCatAds;

internal static partial class Program
{
    /// <summary>同样两字节的 INT 与 UINT 不可互换。下载期间生成的旧预览必须在发送前拒绝。</summary>
    private static async Task Acquire_ChangedLayout_InvalidatesOldWrite()
    {
        await using var station = await AdsStation.StartAsync();
        var device = Configure(station);
        await using var driver = Create(device);
        var before = await driver.AcquireAsync(ReadIntent.Poll, null, default);
        station.Define("GVL.Limit", "INT", 2, [0xFE, 0xFF]);
        var stale = await Send(driver, device, before.Epoch);
        Check(stale.State == DriverWriteState.NotSent && station.WriteCount == 0);
        var changed = await driver.AcquireAsync(ReadIntent.Poll, null, default);
        Check(changed.Kind == BatchKind.Full && changed.Epoch > before.Epoch);
        Check(changed.Samples.Single(x => x.Id == "Limit").Quality == PointQuality.Bad);
        var rejected = await Send(driver, device, changed.Epoch);
        Check(rejected.State == DriverWriteState.NotSent && station.WriteCount == 0);
        station.Define("GVL.Limit", "UINT", 18, [3, 0]);
        var ok = await driver.AcquireAsync(ReadIntent.Poll, null, default);
        Check(ok.Epoch > changed.Epoch && ok.Samples.All(x => x.Quality == PointQuality.Good));
        Check((await Send(driver, device, before.Epoch)).State == DriverWriteState.NotSent);
    }

    /// <summary>模拟符号版本保持不变但服务器回收旧句柄，读侧只重建一次。</summary>
    private static async Task Acquire_InvalidHandle_RebindsAndRecovers()
    {
        await using var station = await AdsStation.StartAsync();
        station.IgnoreLayoutVersion = true;
        var device = Configure(station);
        await using var driver = Create(device);
        var before = await driver.AcquireAsync(ReadIntent.Baseline, null, default);
        station.Define("GVL.Level", "UINT", 18, [0x34, 0x12]);
        var next = await driver.AcquireAsync(ReadIntent.Baseline, null, default);
        Check(next.Epoch > before.Epoch && next.Samples.Single(x => x.Id == "Level").Value is ushort and 0x1234);
        Check(station.WriteCount == 0);
    }

    /// <summary>区分设备静态权限、运行状态、原始类型和明确的 ADS 拒绝码。</summary>
    private static async Task Write_RestrictedAndInvalidValues_DoesNotApply()
    {
        await using var station = await AdsStation.StartAsync();
        var device = Configure(station);
        await using var driver = Create(device);
        var baseline = await driver.AcquireAsync(ReadIntent.Baseline, null, default);
        long epoch = baseline.Epoch;
        var invalid = await driver.WriteOnceAsync(device.Tags[1], 85.5m, epoch, Guid.NewGuid(), default);
        Check(invalid.State == DriverWriteState.NotSent);
        Check((await Send(driver, device, epoch, 1001)).State == DriverWriteState.NotSent);
        station.Running = false;
        Check((await Send(driver, device, epoch)).State == DriverWriteState.NotSent);
        station.Running = true;
        station.RejectWrites = true;
        var denied = await Send(driver, device, epoch);
        Check(denied.State == DriverWriteState.Rejected && denied.NativeStatus.EndsWith("0704", StringComparison.Ordinal));
        station.Define("GVL.Limit", "UINT", 18, [0x20, 0x03], true);
        var read = await driver.AcquireAsync(ReadIntent.Poll, null, default);
        Check(read.Samples.Single(x => x.Id == "Limit").Quality == PointQuality.Bad);
        Check(station.WriteCount == 0 && station.Limit == 800);
    }

    /// <summary>设备完成写入但回执丢失时必须保持未知，重连和主动采集均不重放。</summary>
    private static async Task Write_DroppedReply_UnknownAndNeverReplays()
    {
        await using var station = await AdsStation.StartAsync();
        var device = Configure(station);
        device.TimeoutMs = 1500;
        await using var driver = Create(device);
        var baseline = await driver.AcquireAsync(ReadIntent.Poll, null, default);
        station.DropNextWriteResponse = true;
        var result = await Send(driver, device, baseline.Epoch);
        Check(result.State == DriverWriteState.Unknown && station.WriteCount == 1 && station.Limit == 855,
            $"丢包状态 {result}，写入次数 {station.WriteCount}，设备值 {station.Limit}");
        var recovered = await driver.AcquireAsync(ReadIntent.Poll, null, default);
        Check(recovered.Kind == BatchKind.Full && recovered.Epoch > baseline.Epoch);
        Check(recovered.Samples.Single(x => x.Id == "Limit").Value is ushort and 855 && station.WriteCount == 1);
        Check((await Send(driver, device, baseline.Epoch)).State == DriverWriteState.NotSent);
    }

    /// <summary>用实际发布点表中可写的原生 UInt16 类型调用一次。</summary>
    private static Task<DriverWrite> Send(IDetailedPointDriver driver, Device device, long epoch, ushort value = 855) =>
        driver.WriteOnceAsync(device.Tags[1], value, epoch, Guid.NewGuid(), default);
}
