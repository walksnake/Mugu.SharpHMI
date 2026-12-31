using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TwinCAT.Ads;
using TwinCAT.Ads.SumCommand;
using Mugu.SharpHMI;
using Mugu.SharpHMI.TestFixtures.TwinCatAds;

internal static partial class Program
{
    /// <summary>以厂商的批读实现反查回环夹具，避免自研两端共同误解 F080 布局。</summary>
    private static async Task Poll_BeckhoffSumHandleRead_ValidatesFixture()
    {
        await using var station = await AdsStation.StartAsync();
        station.Level = 0x1234;
        station.Define("GVL.Temp", "REAL", 4, [0, 0, 0x60, 0xC0]);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AmsRouter:LoopbackIP"] = "127.0.0.1", ["AmsRouter:LoopbackPort"] = station.Port.ToString(),
            ["AmsRouter:ChannelPortType"] = "Loopback", ["AmsRouter:ChannelProtocol"] = "Ads"
        }).Build();
        using var client = new AdsClient(config, NullLoggerFactory.Instance);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(new AmsNetId("1.2.3.4.1.1"), 851, limit.Token);
        uint[] handles = [await HandleAsync(client, "GVL.Level", limit.Token),
            await HandleAsync(client, "GVL.Temp", limit.Token)];
        var command = new SumHandleReadAnyType(client, handles, [typeof(ushort), typeof(float)], SumFallbackMode.Sum);
        var result = await command.ReadAsync(limit.Token);
        Check(result.OverallSucceeded && result.Values is [(ushort)0x1234, -3.5f]);
        Check(station.BatchCount == 1 && station.VerifyCount == 0);
        foreach (var handle in handles)
            Check((await client.WriteAsync(0xF006, 0, BitConverter.GetBytes(handle), limit.Token)).Succeeded);
    }

    /// <summary>夹具只提供经典 F003 服务，取得句柄之后的批读完全由 SDK 组包与解码。</summary>
    private static async Task<uint> HandleAsync(AdsClient client, string path, CancellationToken token)
    {
        var result = await client.ReadWriteAsync(0xF003, 0, 4, Encoding.ASCII.GetBytes(path + "\0"), token);
        Check(result.Succeeded && result.Data.Length == 4);
        return BitConverter.ToUInt32(result.Data.Span);
    }

    /// <summary>仅支持单读的站点只探测一次批读，访问拒绝时禁止尝试单读。</summary>
    private static async Task Poll_UnsupportedSum_UsesSingleReadsOnlyForUnsupportedService()
    {
        await using var station = await AdsStation.StartAsync();
        station.SumError = 0x701;
        station.RejectRead = "GVL.Level";
        var device = Configure(station);
        device.Options.Single(o => o.Key == "Acquisition").Value = "Poll";
        await using (var driver = Create(device))
        {
            var first = await driver.AcquireAsync(ReadIntent.Baseline, null, default);
            Check(first.Samples.Single(p => p.Id == "Level").Quality == PointQuality.Bad);
            Check(first.Samples.Single(p => p.Id == "Limit").Value is (ushort)800);
            station.RejectRead = null;
            station.Level = 123;
            var second = await driver.AcquireAsync(ReadIntent.Poll, null, default);
            Check(second.Samples.Single(p => p.Id == "Level").Value is (ushort)123);
            Check(station.BatchCount == 1 && station.VerifyCount == 4);
        }
        station.SumError = 0x704;
        await using var denied = Create(device);
        try { await denied.AcquireAsync(ReadIntent.Baseline, null, default); }
        catch (IOException error) when (error.Message.Contains("00000704"))
        {
            Check(station.VerifyCount == 4 && station.BatchCount == 2);
            return;
        }
        throw new InvalidDataException("ADS 批读访问拒绝未生效");
    }

    /// <summary>第一项拒绝后第二项仍按预留长度正确解码。缺失符号与正常项同站共存。</summary>
    private static async Task Poll_IndependentItemErrorsAndLimits_IsolatesAndSplits()
    {
        await using var station = await AdsStation.StartAsync();
        var device = Configure(station);
        device.Options.Single(x => x.Key == "Acquisition").Value = "Poll";
        device.Options.Add(new() { Key = "MaxBatchItems", Value = "2" });
        device.Tags.Add(new() { Id = "Absent", Address = "GVL.Absent" });
        device.Tags.Add(new() { Id = "Extra", Address = "GVL.Extra" });
        station.Define("GVL.Extra", "UINT", 18, [0x34, 0x12]);
        station.RejectRead = "GVL.Level";
        await using var driver = Create(device);
        var batch = await driver.AcquireAsync(ReadIntent.Poll, null, default);
        var items = batch.Samples.ToDictionary(x => x.Id);
        Check(station.BatchCount == 2 && items.Count == 4);
        Check(items["Absent"].NativeStatus.EndsWith("0710", StringComparison.Ordinal));
        Check(items["Level"].Quality == PointQuality.Bad && items["Level"].Value == null);
        Check(items["Limit"].Value is ushort and 800 && items["Extra"].Value is ushort and 0x1234);
        station.RejectRead = null;
        var next = await driver.AcquireAsync(ReadIntent.Poll, null, default);
        Check(next.Epoch == batch.Epoch && next.Sequence > batch.Sequence && station.BatchCount == 4);
        Check(next.Samples.Single(x => x.Id == "Level").Quality == PointQuality.Good);
    }

    /// <summary>受限文本只读，宽字符零结尾不能按单字节裁切。</summary>
    private static async Task Poll_StringsAndSignedNumbers_PreservesTypes()
    {
        await using var station = await AdsStation.StartAsync();
        var device = Configure(station);
        station.Define("GVL.STRING", "STRING(4)", 30, [.. Encoding.UTF8.GetBytes("阀A"), 0]);
        station.Define("GVL.WSTRING", "WSTRING(2)", 31, [.. Encoding.Unicode.GetBytes("A阀"), 0, 0]);
        station.Define("GVL.Temp", "INT", 2, [0xFE, 0xFF]);
        station.Define("GVL.Scale", "REAL", 4, [0, 0, 0x80, 0x3F]);
        device.Tags.Add(Text("STRING", 4));
        device.Tags.Add(Text("WSTRING", 2));
        device.Tags.Add(new() { Id = "Temp", Address = "GVL.Temp", Type = "Int16" });
        device.Tags.Add(new() { Id = "Scale", Address = "GVL.Scale", Type = "Float32" });
        await using var driver = Create(device);
        var samples = await driver.ReadAsync(default);
        Check(samples["STRING"] is "阀A" && samples["WSTRING"] is "A阀");
        Check(Equals(samples["Temp"], (short)-2) && Equals(samples["Scale"], 1f));
    }

    /// <summary>静止点不更新时间，主动变化只产生相关点的增量采集。</summary>
    private static async Task Notify_ChangedAndQuietPoints_ReturnsDeltaOrHeartbeat()
    {
        await using var station = await AdsStation.StartAsync();
        await using var driver = Create(Configure(station));
        var initial = await driver.AcquireAsync(ReadIntent.Baseline, null, default);
        var quiet = await driver.AcquireAsync(ReadIntent.Poll, null, default);
        Check(quiet.Kind == BatchKind.KeepAlive && quiet.Samples.Count == 0 && station.BatchCount == 1);
        station.Level = 901;
        var delta = await ChangedAsync(driver);
        Check(delta.Kind == BatchKind.Delta && delta.Epoch == initial.Epoch && delta.Sequence > quiet.Sequence);
        Check(delta.Samples.Single() is { Id: "Level", Value: ushort and 901 });
        Check(station.BatchCount == 2 && station.VerifyCount == 0);
    }

    /// <summary>有界队列丢失事件时显式报告坏质量；恢复读只能恢复当前值。</summary>
    private static async Task Notify_QueueOverflow_ReportsGapAndReadsBaseline()
    {
        await using var station = await AdsStation.StartAsync();
        var device = Configure(station);
        device.Options.Add(new() { Key = "NotificationCapacity", Value = "1" });
        await using var driver = Create(device);
        await driver.AcquireAsync(ReadIntent.Baseline, null, default);
        for (ushort level = 500; level < 508; level++) station.Level = level;
        await Task.Delay(120);
        var gap = await ChangedAsync(driver);
        Check(gap.Samples.Count == 2 && gap.Samples.All(x => x.Quality == PointQuality.Bad && x.HasGap));
        var recovered = await driver.AcquireAsync(ReadIntent.Poll, null, default);
        Check(recovered.Kind == BatchKind.Full && recovered.Samples[0].Value is ushort and 507);
        Check(recovered.Samples.All(x => !x.HasGap && x.Quality == PointQuality.Good));
    }

    /// <summary>限定本机回调等待次数，避免把普通保活误作变化。</summary>
    private static async Task<DriverBatch> ChangedAsync(IDetailedPointDriver driver)
    {
        for (int i = 0; i < 20; i++)
        {
            var batch = await driver.AcquireAsync(ReadIntent.Drain, null, default);
            if (batch.Kind != BatchKind.KeepAlive) return batch;
            await Task.Delay(20);
        }
        throw new TimeoutException("未收到 ADS 通知。");
    }
}
