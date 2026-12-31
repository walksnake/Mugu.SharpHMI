namespace Mugu.SharpHMI.MelsecFinsTests;

/// <summary>独立 PLC 端仅在提交标志到达时执行命令，检查线上的每次写入。</summary>
internal static class WordBitTests
{
    private const int Base = 6000;

    /// <summary>两种帧型分别覆盖分散地址和完整的 16 位边界。</summary>
    internal static async Task RunAsync()
    {
        Create_OverlapOrMissingContract_Rejects();
        await WriteAsync_SparseAddresses_PreservesNeighbors();
        await WriteAsync_RejectBusyAndWrongId_DoesNotReplay();
        await WriteAsync_DroppedResponse_DistinguishesCommit();
        await SubmitAsync_SameWord_VerifiesOriginalBit();
    }

    /// <summary>向真实插件配置明确的握手范围。</summary>
    private static Device DeviceFor(int port, params Tag[] tags)
    {
        var device = Station(port, "McTcp", tags);
        Option(device, "WordBitWrite", "PlcHandshake");
        Option(device, "WordBitBase", "6000");
        return device;
    }

    /// <summary>只读别名不能误取握手内容，普通整字与可写位不能重叠。</summary>
    private static void Create_OverlapOrMissingContract_Rejects()
    {
        var tag = Point("A", "D60.0", "Bool", "ReadWrite");
        var missing = Station(1, "McTcp", tag);
        Option(missing, "WordBitWrite", "PlcHandshake");
        Reject(() => Driver(missing));
        foreach (var other in new[] { Point("B", "D5999", "Int32"), Point("B", "D6021"),
            Point("B", "D60", access: "ReadWrite"), Point("B", "D60.0", "Bool", "ReadWrite"),
            Point("B", "D2.0", "Bool", "WriteOnly"), Point("B", "D2.16", "Bool") })
            Reject(() => Driver(DeviceFor(1, tag, other)));
    }

    /// <summary>用分散的模拟地址验证同字多位写入，避免依赖具体设备的点表。</summary>
    private static async Task WriteAsync_SparseAddresses_PreservesNeighbors()
    {
        // 在 37 个不连续的字上交错分配 97 个目标，再用 D9 单独覆盖全部位号。
        var addresses = Enumerable.Range(0, 97)
            .Select(i => $"D{100 + 3 * (i % 37)}.{i % 16}").Distinct().ToList();
        Equal(97, addresses.Count);
        addresses.AddRange(Enumerable.Range(0, 16).Select(i => $"D9.{i}"));
        var tags = addresses.Select((v, i) => Point($"P{i}", v, "Bool", "ReadWrite")).ToArray();
        await using var server = new MitsubishiSlave();
        var device = DeviceFor(server.Port, tags);
        Option(device, "Frame", "4E");
        Option(device, "DeviceSpec", "IqR");
        server.AfterWordWrite = (start, count) => Apply(server.Words, start, count, 1);
        await using var driver = Driver(device);
        await driver.ReadAsync(default);
        foreach (var tag in tags)
            await CheckAddressAsync(server, driver, tag);
    }

    /// <summary>读取只用原地址，置位和复位分别保留 PLC 同期更新的邻位。</summary>
    private static async Task CheckAddressAsync(MitsubishiSlave server, IDetailedPointDriver driver, Tag tag)
    {
        var parts = tag.Address[1..].Split('.');
        int number = int.Parse(parts[0]), bit = int.Parse(parts[1]);
        server.Words[number] = 0xa5a4;
        foreach (bool value in new[] { true, true, false })
        {
            int before = server.Words[number] ^ (1 << ((bit + 1) % 16));
            Equal(DriverWriteState.Acknowledged, (await Send(driver, tag, value)).State);
            Equal((ushort)(value ? before | (1 << bit) : before & ~(1 << bit)), server.Words[number]);
            var batch = await driver.AcquireAsync(ReadIntent.Verify, tag.Id, default);
            Equal(value, batch.Samples.Single().Value);
        }
    }

    /// <summary>应答区的结果和归属分别校验，忙碌时不覆盖暂存内容。</summary>
    private static async Task WriteAsync_RejectBusyAndWrongId_DoesNotReplay()
    {
        await using var server = new MitsubishiSlave();
        var tag = Point("A", "D60.0", "Bool", "ReadWrite");
        await using var driver = Driver(DeviceFor(server.Port, tag));
        await driver.ReadAsync(default);
        Reject(() => driver.ValidateCandidate(tag, 1));
        server.Words[Base + 12] = 1;
        Equal(DriverWriteState.NotSent, (await Send(driver, tag, true)).State);
        server.Words[Base + 12] = 0;
        var id = Guid.NewGuid();
        server.AfterWordWrite = (s, n) => Apply(server.Words, s, n, 2);
        Equal(DriverWriteState.Rejected, (await driver.WriteOnceAsync(tag, true, driver.Epoch, id, default)).State);
        Equal(DriverWriteState.NotSent, (await driver.WriteOnceAsync(tag, true, driver.Epoch, id, default)).State);
        server.AfterWordWrite = (s, n) => Apply(server.Words, s, n, 0);
        Equal(DriverWriteState.Unknown, (await Send(driver, tag, true)).State);
        Equal(DriverWriteState.NotSent, (await Send(driver, tag, true)).State);
        Equal(4, server.WriteCount);
        Equal((ushort)0, server.Words[60]);
    }

    /// <summary>请求暂存和发布标志都可能丢回执，只有后者存在动作生效的不确定性。</summary>
    private static async Task WriteAsync_DroppedResponse_DistinguishesCommit()
    {
        foreach (bool published in new[] { false, true })
        {
            await using var server = new MitsubishiSlave();
            var tag = Point("A", "D60.0", "Bool", "ReadWrite");
            server.AfterWordWrite = (start, count) =>
            {
                if (start == Base && published) server.DropNextWriteResponse = true;
                Apply(server.Words, start, count, 1);
            };
            server.DropNextWriteResponse = !published;
            await using var driver = Driver(DeviceFor(server.Port, tag));
            await driver.ReadAsync(default);
            var result = await Send(driver, tag, true);
            Equal(published ? DriverWriteState.Unknown : DriverWriteState.NotSent, result.State);
            await driver.ReadAsync(default);
            Equal(published ? 2 : 1, server.WriteCount);
            Equal(published, (server.Words[60] & 1) != 0);
        }
    }

    /// <summary>通过正式插件和写协调器发起置位复位，模拟 PLC 同期更新反馈位。</summary>
    private static async Task SubmitAsync_SameWord_VerifiesOriginalBit()
    {
        await using var server = new MitsubishiSlave();
        await using var composition = new Composition(["Mugu.SharpHMI.Operations"],
            items => Composition.Discover(items, Path.Combine(AppContext.BaseDirectory, "HmiPlugins")));
        var station = DeviceFor(server.Port, Point("Home", "D60.0", "Bool", "ReadWrite"),
            Point("Move", "D60.1", "Bool", "ReadWrite"), Point("Feedback", "D60.4", "Bool"));
        server.AfterWordWrite = (start, count) => Apply(server.Words, start, count, 1, 4);
        await using var engine = composition.Create(new HmiSettings { Devices = { station } });
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Changed += samples => { if (samples["Test.Home"].IsGood) ready.TrySetResult(); };
        engine.Start();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var down = engine.Preview("Set", bit: "Test.Home");
        Equal(WriteState.Readback, (await engine.SubmitWhileHeldAsync(down, default)).State);
        Equal((ushort)17, server.Words[60]);
        Equal(WriteState.Readback, (await engine.SubmitAsync(engine.Preview("Set", bit: "Test.Move"), true)).State);
        Equal((ushort)3, server.Words[60]);
        Equal(WriteState.Readback, (await engine.SubmitAsync(engine.Preview("Reset", bit: "Test.Home"), true)).State);
        Equal((ushort)18, server.Words[60]);
        Equal(WriteState.Readback, (await engine.SubmitAsync(engine.Preview("Reset", bit: "Test.Move"), true)).State);
        Equal((ushort)0, server.Words[60]);
    }

    /// <summary>测试端通过固定字布局独立解释请求，模拟同字反馈变化和迟到的旧应答。</summary>
    private static void Apply(StationTable<ushort> words, long start, int count, ushort result, int? neighbor = null)
    {
        if (start == Base && count == 12) return;
        if (start != Base + 12 || count != 1 || words[start] != 1)
            throw new InvalidDataException("越过了位写专用区。");
        if (result == 1)
        {
            long target = words[Base + 8] + words[Base + 9] * 65536L;
            int bit = words[Base + 10], mask = 1 << bit;
            int previous = words[target] ^ (1 << (neighbor ?? (bit + 1) % 16));
            words[target] = (ushort)(words[Base + 11] == 1 ? previous | mask : previous & ~mask);
        }
        if (result != 0)
            for (int i = 0; i < 8; i++) words[Base + 13 + i] = words[Base + i];
        words[Base + 21] = result;
        words[start] = 0;
    }
}
