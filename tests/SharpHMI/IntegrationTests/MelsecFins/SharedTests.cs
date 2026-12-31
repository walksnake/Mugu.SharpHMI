namespace Mugu.SharpHMI.MelsecFinsTests;

/// <summary>对两个公开驱动入口采用完全相同的质量、位宽和单次写入验收。</summary>
internal static class SharedTests
{
    /// <summary>每个场景在独立从站上复验。</summary>
    public static async Task RunAsync()
    {
        foreach (string mode in new[] { "McTcp", "FinsUdp" })
        {
            Create_InvalidOptionsOrRanges_Rejects(mode);
            await ReadAsync_TypedFields_UsesDeclaredOrder(mode);
            await ReadAsync_BadBlock_LeavesOtherPointsGood(mode);
            await WriteAsync_CheckBeforeAndAfterSend_ClassifiesResults(mode);
            await WriteAsync_LostResponse_NoReplay(mode);
        }
    }

    /// <summary>覆盖站内别名、只写站、未知参数和重复键。</summary>
    private static void Create_InvalidOptionsOrRanges_Rejects(string mode)
    {
        Reject(() => Driver(Station(5001, mode, Point("仅写", "D10", access: "WriteOnly"))));
        Reject(() => Driver(Station(5001, mode, Point("文本", "D10", "String"))));
        var seed = Point("双字", "D10", "UInt32", "ReadWrite");
        var overlap = Station(5001, mode, seed, Point("别名", "D11", access: "WriteOnly"));
        Option(overlap, "WordOrder", "HighFirst");
        Reject(() => Driver(overlap));
        var invalid = Station(5001, mode, Point("点", "D100"));
        Option(invalid, "Typo", "x");
        Reject(() => Driver(invalid));
        invalid.Options.RemoveAt(invalid.Options.Count - 1);
        Option(invalid, "WordOrder", "LowFirst");
        Option(invalid, "WordOrder", "HighFirst");
        Reject(() => Driver(invalid));
    }

    /// <summary>固定底层字验证符号、浮点、多字序和文本强度。</summary>
    private static async Task ReadAsync_TypedFields_UsesDeclaredOrder(string mode)
    {
        await using var station = new StationPair(mode);
        var words = station.Site.Words;
        words[1] = 65534;
        words[2] = 0x3344;
        words[3] = 0x1122;
        words[4] = 0x3f80;
        var real = Point("浮点", "D4", "Float32", "ReadWrite");
        real.Options.Add(new() { Key = "WordOrder", Value = "HighFirst" });
        var text = Point("文本", "D6", "String", "ReadWrite");
        text.WordCount = 4;
        var device = Station(station.Site.Port, mode, Point("负值", "D1", "Int16"),
            Point("数值", "D2", "UInt32"), real, text, Point("重复", "D2"));
        Option(device, "WordOrder", "LowFirst");
        await using var driver = Driver(device);
        var batch = await driver.ReadAsync(default);
        Equal((short)-2, batch["负值"]);
        Equal(0x11223344u, batch["数值"]);
        Equal(1.0f, batch["浮点"]);
        Equal(1, station.Site.ReadCount);
        await driver.WriteAsync(text, "批号01", default);
        Equal("批号01", (await driver.ReadAsync(default))["文本"]);
        Equal(DriverWriteState.NotSent, (await Send(driver, text, "批号001")).State);
        Equal(DriverWriteState.NotSent, (await Send(driver, real, double.NaN)).State);
        await driver.WriteAsync(real, -2.0f, default);
        Equal((ushort)0xc000, words[4]);
        Equal((ushort)0, words[5]);
    }

    /// <summary>单段结束码不影响后续正确数据，兼容接口排除坏点。</summary>
    private static async Task ReadAsync_BadBlock_LeavesOtherPointsGood(string mode)
    {
        await using var station = new StationPair(mode);
        station.Site.Words[20] = 72;
        var device = Station(station.Site.Port, mode, Point("A", "D0"), Point("B", "D1"), Point("C", "D20"));
        await using var driver = Driver(device);
        station.Site.NextFault = FixtureFault.Reject;
        var batch = await driver.AcquireAsync(ReadIntent.Baseline, null, default);
        Equal(BatchKind.Full, batch.Kind);
        Equal(PointQuality.Bad, batch.Samples[0].Quality);
        Equal(mode == "McTcp" ? "0xC051" : "0x1103", batch.Samples[1].NativeStatus);
        Equal(PointQuality.Good, batch.Samples[2].Quality);
        Equal((ushort)72, batch.Samples[2].Value);
        Equal(true, batch.Samples[2].ObservedAt > 0);
        station.Site.NextFault = FixtureFault.Reject;
        Equal(1, (await driver.ReadAsync(default)).Count);
        var verify = await driver.AcquireAsync(ReadIntent.Verify, "B", default);
        Equal(BatchKind.Delta, verify.Kind);
        Equal(1, verify.Samples.Count);
        Equal("B", verify.Samples.Single().Id);
        Equal(batch.Epoch, verify.Epoch);
        Equal(3L, verify.Sequence);
    }

    /// <summary>写前的取消和失效票据不能触发设备请求，写后区分拒绝与未知。</summary>
    private static async Task WriteAsync_CheckBeforeAndAfterSend_ClassifiesResults(string mode)
    {
        await using var station = new StationPair(mode);
        var tag = Point("上限", "D101", access: "ReadWrite");
        tag.Minimum = 10;
        tag.Maximum = 1000;
        var device = Station(station.Site.Port, mode, Point("液位", "D100"), tag);
        await using var driver = Driver(device);
        Equal(DriverWriteState.NotSent, (await Send(driver, tag, 855)).State);
        await driver.ReadAsync(default);
        Equal(DriverWriteState.NotSent, (await Send(driver, tag, 855, driver.Epoch - 1)).State);
        Equal(DriverWriteState.NotSent, (await Send(driver, tag, 855.5m)).State);
        Equal(DriverWriteState.NotSent, (await Send(driver, tag, 1001)).State);
        Equal(DriverWriteState.NotSent, (await Send(driver, device.Tags[0], 855)).State);
        var cancel = await driver.WriteOnceAsync(tag, 855, driver.Epoch, Guid.NewGuid(), new CancellationToken(true));
        Equal(DriverWriteState.NotSent, cancel.State);
        Equal(0, station.Site.WriteCount);
        station.Site.NextFault = FixtureFault.Reject;
        Equal(DriverWriteState.Rejected, (await Send(driver, tag, 855)).State);
        station.Site.NextFault = FixtureFault.Uncertain;
        var uncertain = await Send(driver, tag, 855);
        Equal(DriverWriteState.Unknown, uncertain.State);
        Equal(mode == "McTcp" ? "0xD001" : "0x0040", uncertain.NativeStatus);
        Equal(2, station.Site.WriteCount);
    }

    /// <summary>模拟站确已执行写入，客户端未收到回应。重连核对时不允许隐式重放。</summary>
    private static async Task WriteAsync_LostResponse_NoReplay(string mode)
    {
        await using var station = new StationPair(mode);
        var tag = Point("上限", "D101", access: "ReadWrite");
        var device = Station(station.Site.Port, mode, tag);
        device.TimeoutMs = 400;
        await using var driver = Driver(device);
        await driver.ReadAsync(default);
        long original = driver.Epoch;
        station.Site.DropNextWriteResponse = true;
        Equal(DriverWriteState.Unknown, (await Send(driver, tag, 855)).State);
        Equal((ushort)855, station.Site.Words[101]);
        Equal(true, driver.Epoch > original);
        Equal(DriverWriteState.NotSent, (await Send(driver, tag, 123, original)).State);
        Equal((ushort)855, (await driver.ReadAsync(default))["上限"]);
        Equal(DriverWriteState.NotSent, (await Send(driver, tag, 123, original)).State);
        Equal(1, station.Site.WriteCount);
    }

    /// <summary>按协议选择独立回环端，禁用外部地址。</summary>
    private sealed class StationPair(string mode) : IAsyncDisposable
    {
        public FixtureStation Site { get; } = mode == "McTcp" ? new MitsubishiSlave() : new FinsSlave();
        /// <summary>确保关闭本用例使用的全部端口。</summary>
        public ValueTask DisposeAsync() => ((IAsyncDisposable)Site).DisposeAsync();
    }
}
