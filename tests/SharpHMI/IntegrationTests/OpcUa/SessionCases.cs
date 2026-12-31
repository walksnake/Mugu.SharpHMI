using Mugu.SharpHMI;
using Mugu.SharpHMI.TestFixtures.OpcUa;
using Opc.Ua;
using static OpcUaTests.Program;

namespace OpcUaTests;

/// <summary>真实 SDK 回环服务，额外断言物理设备写入次数。</summary>
internal static class SessionCases
{
    /// <summary>验证订阅增量和主动新读，客户端不得使用历史通知确认写操作。</summary>
    public static async Task Subscribe_ValueChanged_ObservesDeltaAndFreshRead()
    {
        await using var station = await UaStation.StartAsync();
        var device = Settings(station);
        await using var driver = Create(device);
        var first = await driver.Read();
        Check(first.Kind == BatchKind.Full && first.Epoch == 1 && first.Sample("Level").Value is (ushort)485);
        Check(driver.RevisedSubscription?.Items.Count == 2 && driver.RevisedSubscription.PublishingMs > 0);
        station.Level = 720;
        var update = await WaitDeltaAsync(driver, 720);
        Check(update.Sequence > first.Sequence && update.Epoch == first.Epoch);
        Check(update.Sample("Level").ObservedAt > 0 && update.Sample("Level").SourceUtc != null);
        var result = await driver.Write(device.Tags[1], (ushort)855);
        Check(result.State == DriverWriteState.Acknowledged && station.WriteCount == 1 && station.Limit == 855);
        var verify = await driver.AcquireAsync(ReadIntent.Verify, "Limit", default);
        Check(verify.Kind == BatchKind.Delta && verify.Samples.Single().Value is (ushort)855);
        Check(verify.Samples.Single().ServerUtc.HasValue && verify.Samples.Single().NativeStatus == "0x00000000");
    }

    /// <summary>只等待有限个订阅周期，禁止用轮询读取冒充回调。</summary>
    private static async Task<DriverBatch> WaitDeltaAsync(Mugu.SharpHMI.OpcUa.OpcUaDriver driver, ushort value)
    {
        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(65);
            var batch = await driver.Read(ReadIntent.Drain);
            if (batch.Kind == BatchKind.Delta && batch.Samples.Any(v => v.Id == "Level" && Equals(v.Value, value)))
                return batch;
        }
        throw new InvalidOperationException("未收到目标增量");
    }

    /// <summary>交叉检查数值 NodeId、布尔量、整数、浮点、文本和通道拆分。</summary>
    public static async Task Poll_OperationLimitsAndScalarTypes_DecodesEachMember()
    {
        await using var station = await UaStation.StartAsync();
        var device = Settings(station, new Tag { Id = "Numeric", Address = "i=1001" },
            new Tag { Id = "Count", Address = "s=Count", Type = "Int32" },
            new Tag { Id = "Running", Address = "s=Running", Type = "Bool" },
            new Tag { Id = "Float", Address = "s=Float", Type = "Float32" },
            new Tag { Id = "Text", Address = "s=Name", Type = "String" },
            new Tag { Id = "Byte", Address = "s=Byte", Access = "ReadWrite",
                Options = { new() { Key = "NativeType", Value = "Byte" } } });
        device.Options.Single(o => o.Key == "Acquisition").Value = "Poll";
        await using var driver = Create(device);
        var batch = await driver.Read(ReadIntent.Poll);
        Check(batch.Samples.Count == 8 && batch.Samples.All(s => s.Quality == PointQuality.Good));
        Check(batch.Sample("Numeric").Value is (ushort)0x1234 && batch.Sample("Count").Value is -2);
        Check(batch.Sample("Float").Value is 1.0f && batch.Sample("Text").Value is "液");
        Check(batch.Sample("Running").Value is true && batch.Sample("Byte").Value is (ushort)254);
        Check((await driver.Write(device.Tags[7], (ushort)256)).State == DriverWriteState.NotSent);
        Check((await driver.Write(device.Tags[7], (ushort)255)).State == DriverWriteState.Acknowledged);
        Check((await driver.Read()).Sample("Byte").Value is (ushort)255 && station.WriteCount == 1);
        station.Level = 805;
        Check((await driver.Read(ReadIntent.Poll)).Sample("Level").Value is (ushort)805);
    }

    /// <summary>坏质量、未知节点和类型不匹配均只影响各自测点。</summary>
    public static async Task Read_BadAndUncertain_KeepsOtherSamples()
    {
        await using var station = await UaStation.StartAsync();
        var device = Settings(station, new Tag { Id = "Unknown", Address = "s=NotPresent" },
            new Tag { Id = "WrongType", Address = "s=Float" }, new Tag { Id = "Absent", Address = "s=Limit" });
        device.Tags[4].Options.Single().Value = "urn:missing";
        await using var driver = Create(device);
        station.SetLevelQuality(StatusCodes.BadSensorFailure);
        var first = await driver.Read();
        Check(first.Sample("Level").Quality == PointQuality.Bad && first.Sample("Limit").Value is (ushort)800);
        Check(first.Sample("Level").NativeStatus == $"0x{StatusCodes.BadSensorFailure:X8}");
        Check(first.Samples.Skip(2).All(v => v.Quality == PointQuality.Bad));
        station.SetLevelQuality(StatusCodes.UncertainLastUsableValue);
        Check((await driver.Read()).Sample("Level").Quality == PointQuality.Uncertain);
        station.Level = 652;
        Check((await driver.Read()).Sample("Level").Value is (ushort)652);
    }

    /// <summary>客户端声明、当前用户权限、类型和确认代次都限制写入。</summary>
    public static async Task Write_AccessAndTypeChanges_NeverSendsRejectedWrites()
    {
        await using var station = await UaStation.StartAsync();
        var device = Settings(station, new Tag { Id = "ReadOnly", Address = "s=ReadOnly", Access = "ReadWrite" });
        await using var driver = Create(device);
        var batch = await driver.Read();
        Check((await driver.Write(device.Tags[0], (ushort)1)).State == DriverWriteState.NotSent);
        Check((await driver.Write(device.Tags[1], (short)855)).State == DriverWriteState.NotSent);
        Check((await driver.Write(device.Tags[2], (ushort)0)).State == DriverWriteState.NotSent);
        station.ChangeLimitType();
        Check((await driver.Write(device.Tags[1], (ushort)855)).State == DriverWriteState.NotSent);
        Check(driver.Epoch > batch.Epoch && station.WriteCount == 0);
    }

    /// <summary>同端点重启并变更命名空间索引，只允许新一代读取。</summary>
    public static async Task Reconnect_NamespaceChanges_RejectsOldTicket()
    {
        await using var station = await UaStation.StartAsync();
        var device = Settings(station);
        await using var driver = Create(device);
        var original = await driver.Read();
        var index = station.NamespaceIndex;
        await station.StopAsync();
        await ThrowsAsync<IOException>(() => driver.Read());
        await station.RestartAsync();
        station.Level = 930;
        var rebased = await driver.Read();
        Check(index == 2 && station.NamespaceIndex == 4 && rebased.Epoch > original.Epoch);
        Check(rebased.Sample("Level").Value is (ushort)930);
        Check((await driver.Write(device.Tags[1], (ushort)850, original.Epoch)).State == DriverWriteState.NotSent);
        Check(station.WriteCount == 0);
    }

    /// <summary>积压时先给出明确坏质量，再取得独立基线。</summary>
    public static async Task Drain_QueueOverflow_ReportsGapAndResets()
    {
        await using var station = await UaStation.StartAsync();
        var device = Settings(station);
        device.Options.Add(new() { Key = "BufferSize", Value = "1" });
        await using var driver = Create(device);
        await driver.Read();
        for (ushort value = 600; value < 605; value++)
        {
            station.Level = value;
            await Task.Delay(110);
        }
        var gap = await driver.Read(ReadIntent.Drain);
        Check(gap.Kind == BatchKind.Delta && gap.Sample("Level").Quality == PointQuality.Bad);
        var baseline = await driver.Read(ReadIntent.Poll);
        Check(baseline.Kind == BatchKind.Full && baseline.Sample("Level").Value is (ushort)604);
    }

    /// <summary>写前排队的旧通知在回读之后到达也不得覆盖新值。</summary>
    public static async Task Verify_QueuedNotificationsStayBehindBarrier_NoRegression()
    {
        await using var station = await UaStation.StartAsync();
        var device = Settings(station);
        await using var driver = Create(device);
        await driver.Read();
        station.Limit = 730;
        await Task.Delay(230);
        Check((await driver.Write(device.Tags[1], (ushort)920)).State == DriverWriteState.Acknowledged);
        var verified = await driver.AcquireAsync(ReadIntent.Verify, "Limit", default);
        Check(verified.Sample("Limit").Value is (ushort)920);
        await Task.Delay(120);
        for (int i = 0; i < 6; i++)
        {
            var batch = await driver.Read(ReadIntent.Drain);
            Check(batch.Samples.Where(s => s.Id == "Limit").All(s => s.Value is (ushort)920));
        }
        Check(station.WriteCount == 1);
    }
}
