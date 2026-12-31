namespace Mugu.SharpHMI.MelsecFinsTests;

/// <summary>独立数据报测试路由、SID 和按位寻址，不接外部设备。</summary>
internal static class FinsTests
{
    /// <summary>覆盖节点校验、位边界、SID 回绕与丢应答。</summary>
    public static async Task RunAsync()
    {
        Create_BadAreaOrRoute_Rejects();
        Rent_SidWrapAndTimeout_DefersReuse();
        await ExchangeAsync_F1ToF4_MatchesManualVectors();
        await ExchangeAsync_WordAndBitAreas_PreservesNeighbours();
        await ReadAsync_WrongOriginAndSid_IgnoresStalePackets();
        await ReadAsync_SharedPort_DoesNotBlockHealthyStation();
        await ReadAsync_TinyDatagram_DoesNotSplitScalars();
    }

    /// <summary>区域限额、只读 AR、未核准 DM 位写和不明确的双字序都要拒绝。</summary>
    private static void Create_BadAreaOrRoute_Rejects()
    {
        foreach (var point in new[] { Point("x", "A1", access: "ReadWrite"), Point("x", "D1.00", "Bool", "ReadWrite"),
            Point("x", "E0"), Point("x", "W512"), Point("x", "CIO6144"), Point("x", "D32768"),
            Point("x", "H1.16", "Bool"), Point("x", "W1.0"), Point("x", "D1", "Int32") })
            Reject(() => Driver(Station(9600, "FinsUdp", point)));
        foreach (var key in new[] { "LocalAddress", "SourceNode", "DestinationNode" })
        {
            var device = Station(9600, "FinsUdp", Point("x", "D1"));
            device.Options.RemoveAll(o => o.Key == key);
            Reject(() => Driver(device));
        }
        var mixed = Station(9600, "FinsUdp", Point("x", "W2", access: "ReadWrite"),
            Point("y", "WR2.15", "Bool", "ReadWrite"));
        Reject(() => Driver(mixed));
        var same = Station(9600, "FinsUdp", Point("x", "D1"));
        same.Options.Single(o => o.Key == "SourceNode").Value = "20";
        Reject(() => Driver(same));
    }

    /// <summary>用可控时间占满服务号空间并验证八位回绕，不依赖长时间等待。</summary>
    private static void Rent_SidWrapAndTimeout_DefersReuse()
    {
        var clock = new ManualTime();
        var guard = new SidGuard();
        var seen = new HashSet<byte>();
        byte timedOut = guard.Rent(clock);
        guard.Release(timedOut, 150, clock);
        for (int i = 0; i < 255; i++) seen.Add(guard.Rent(clock));
        Equal(false, seen.Contains(timedOut));
        Equal(255, seen.Count);
        bool rejected = false;
        try { guard.Rent(clock); }
        catch (DriverRejectedException) { rejected = true; }
        Equal(true, rejected);
        clock.Millis = 150;
        Equal(timedOut, guard.Rent(clock));
    }

    /// <summary>手工给出的请求和应答必须与实际 UDP 报文逐字节一致。</summary>
    private static async Task ExchangeAsync_F1ToF4_MatchesManualVectors()
    {
        await using var server = new FinsSlave();
        server.Words[100] = 0x1234;
        var tag = Point("值", "D100", access: "ReadWrite");
        await using var driver = Driver(Station(server.Port, "FinsUdp", tag));
        Equal((ushort)0x1234, (await driver.ReadAsync(default))["值"]);
        Hex("80 00 02 00 14 00 00 0A 00 21 01 01 82 00 64 00 00 01", server.LastRequest);
        Hex("C0 00 02 00 0A 00 00 14 00 21 01 01 00 00 12 34", server.LastResponse);
        Equal(DriverWriteState.Acknowledged, (await Send(driver, tag, 0x1234)).State);
        Hex("80 00 02 00 14 00 00 0A 00 22 01 02 82 00 64 00 00 01 12 34", server.LastRequest);
        Hex("C0 00 02 00 0A 00 00 14 00 22 01 02 00 00", server.LastResponse);
    }

    /// <summary>一段位读取可跨相邻字，位写不能影响同字其他位。</summary>
    private static async Task ExchangeAsync_WordAndBitAreas_PreservesNeighbours()
    {
        await using var server = new FinsSlave();
        server.Cio[10] = 12;
        server.Work[20] = 0x8001;
        server.Hold[511] = 0x8000;
        server.Aux[447] = 42;
        server.Words[32767] = 1;
        var ready = Point("就绪", "W20.15", "Bool", "ReadWrite");
        var dm = Point("DM", "DM32767.01", "Bool", "ReadWrite");
        var device = Station(server.Port, "FinsUdp", Point("通道", "CIO10"), ready, Point("邻位", "WR21.00", "Bool"),
            Point("保持", "H511.15", "Bool"), Point("辅助", "AR447"), dm);
        Option(device, "AllowDmBitWrite", "true");
        await using var driver = Driver(device);
        var data = await driver.ReadAsync(default);
        Equal(5, server.ReadCount);
        Equal((ushort)12, data["通道"]);
        Equal(true, data["就绪"]);
        Equal(false, data["邻位"]);
        Equal(true, data["保持"]);
        Equal((ushort)42, data["辅助"]);
        await driver.WriteAsync(ready, false, default);
        Equal((ushort)1, server.Work[20]);
        await driver.WriteAsync(dm, true, default);
        Equal((ushort)3, server.Words[32767]);
        Hex("02 7F FF 01 00 01 01", server.LastRequest[12..]);
        Equal("W:335:1", driver.TargetKey(ready));
    }

    /// <summary>错站、错方向、错来源的报文超时后作废，迟到及重复数据不刷新采样。</summary>
    private static async Task ReadAsync_WrongOriginAndSid_IgnoresStalePackets()
    {
        await using var server = new FinsSlave();
        var device = Station(server.Port, "FinsUdp", Point("状态", "W1.00", "Bool"));
        device.TimeoutMs = 160;
        await using var driver = Driver(device);
        foreach (var bad in new[] { FixtureFault.WrongOrigin, FixtureFault.WrongRoute, FixtureFault.Reserved,
                     FixtureFault.WrongCommand, FixtureFault.WrongSequence })
        {
            server.NextFault = bad;
            await Fault<OperationCanceledException>(() => driver.ReadAsync(default));
        }
        server.NextFault = FixtureFault.BadData;
        await Fault<InvalidDataException>(() => driver.ReadAsync(default));
        server.NextFault = FixtureFault.BadLength;
        await Fault<InvalidDataException>(() => driver.ReadAsync(default));
        server.NextFault = FixtureFault.Duplicate;
        Equal(false, (await driver.ReadAsync(default))["状态"]);
        server.Work[1] = 1;
        server.NextFault = FixtureFault.StaleThenGood;
        Equal(true, (await driver.ReadAsync(default))["状态"]);
    }

    /// <summary>客户端共享同一 UDP 端口，故障站不占用其他站的等待时间。</summary>
    private static async Task ReadAsync_SharedPort_DoesNotBlockHealthyStation()
    {
        await using var a = new FinsSlave();
        await using var b = new FinsSlave();
        var provider = new FinsProvider();
        var da = Station(a.Port, "FinsUdp", Point("液位", "D100"));
        var db = Station(b.Port, "FinsUdp", Point("液位", "D100"));
        db.TimeoutMs = 400;
        a.Words[100] = 720;
        b.Words[100] = 485;
        await using var first = provider.Create(da);
        await using var second = provider.Create(db);
        await Task.WhenAll(first.ReadAsync(default), second.ReadAsync(default));
        b.NextFault = FixtureFault.Drop;
        var stalled = second.ReadAsync(default);
        Equal((ushort)720, (await first.ReadAsync(default))["液位"]);
        Equal(false, stalled.IsCompleted);
        await Fault<OperationCanceledException>(() => stalled);
        Equal((ushort)485, (await second.ReadAsync(default))["液位"]);
        await second.DisposeAsync();
        Equal((ushort)720, (await first.ReadAsync(default))["液位"]);
    }

    /// <summary>缩小数据报预算后，多字值仍然由一个请求读写。</summary>
    private static async Task ReadAsync_TinyDatagram_DoesNotSplitScalars()
    {
        await using var server = new FinsSlave();
        var tag = Point("双字", "D1", "UInt32", "ReadWrite");
        var device = Station(server.Port, "FinsUdp", Point("一", "D0"), tag, Point("二", "D3"));
        Option(device, "WordOrder", "HighFirst");
        Option(device, "MaxDatagram", "22");
        await using var driver = Driver(device);
        await driver.ReadAsync(default);
        Equal(3, server.ReadCount);
        await driver.WriteAsync(tag, 0x11223344u, default);
        Hex("11 22 33 44", server.LastRequest[18..]);
    }

    /// <summary>以毫秒为单位驱动 SID 保护期。</summary>
    private sealed class ManualTime : TimeProvider
    {
        public long Millis { get; set; }
        public override long TimestampFrequency => 1000;
        /// <summary>只在用例显式推进时改变时间。</summary>
        public override long GetTimestamp() => Millis;
    }
}
