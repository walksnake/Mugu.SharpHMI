namespace Mugu.SharpHMI.MelsecFinsTests;

/// <summary>从宿主清单加载两个驱动，测试配置冻结、目标冲突和真实读后核对。</summary>
internal static class EngineTests
{
    /// <summary>独立进程通过正式插件入口发现协议，不向引擎硬编码驱动实现。</summary>
    public static async Task RunAsync()
    {
        await using var services = new Composition(["Mugu.SharpHMI.Operations"],
            items => Composition.Discover(items, Path.Combine(AppContext.BaseDirectory, "HmiPlugins")));
        Create_NativeDeclarations_RejectsConflicts(services);
        await RunAsync_FrozenDevices_ReadsAndWritesMixedTargets(services);
    }

    /// <summary>目标与激活参数在连接之前检查，短长规格或协议名变化不能规避写入互斥。</summary>
    private static void Create_NativeDeclarations_RejectsConflicts(Composition services)
    {
        var wide = Station(5500, "McTcp", Point("A", "D100", "Int32", "ReadWrite"));
        var narrow = Station(5500, "SlmpTcp", Point("B", "D101", access: "ReadWrite"));
        narrow.Id = "Second";
        Option(narrow, "DeviceSpec", "IqR");
        Reject(() => services.Create(new HmiSettings { Devices = { wide, narrow } }));
        var handshake = Station(5500, "McTcp", Point("P", "D60.0", "Bool", "ReadWrite"));
        Option(handshake, "WordBitWrite", "PlcHandshake");
        Option(handshake, "WordBitBase", "100");
        Reject(() => services.Create(new HmiSettings { Devices = { handshake, narrow } }));
        var missing = new Device { Driver = "McTcp", Host = "127.0.0.1", Id = "NoPort", Tags = { Point("x", "D1") } };
        Reject(() => services.Create(new HmiSettings { Devices = { missing } }));
        var mixed = Station(9500, "FinsUdp", Point("x", "D1"));
        mixed.Tags[0].Offset = 0;
        Reject(() => services.Create(new HmiSettings { Devices = { mixed } }));
        var word = Station(9500, "FinsUdp", Point("A", "W20", access: "ReadWrite"));
        var bit = Station(9500, "FinsUdp", Point("B", "WR20.03", "Bool", "ReadWrite"));
        bit.Id = "Alias";
        Reject(() => services.Create(new HmiSettings { Devices = { word, bit } }));
    }

    /// <summary>同名点跨站计算，确认前不发送，提交后核对新采样。</summary>
    private static async Task RunAsync_FrozenDevices_ReadsAndWritesMixedTargets(Composition services)
    {
        await using var a = new MitsubishiSlave();
        await using var b = new FinsSlave();
        a.Words[100] = 720;
        b.Words[100] = 485;
        var config = new HmiSettings();
        AddDevice(config, "A", a.Port, "McTcp");
        AddDevice(config, "B", b.Port, "FinsUdp");
        config.Calculations.Add(new() { Id = "Diff", Function = "Subtract", Args = "A.Level,B.Level" });
        await using var engine = services.Create(config);
        config.Devices[1].Tags[1].Address = "D200";
        config.Devices[0].Options.Clear();
        var sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Changed += batch => { if (batch["Calc.Diff"].IsGood) sampled.TrySetResult(); };
        engine.Start();
        await sampled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Equal(235m, engine.Snapshot["Calc.Diff"].Value);
        await WriteAsync_ConfirmAndReadback(engine, a, "A");
        await WriteAsync_ConfirmAndReadback(engine, b, "B");
        await WriteAsync_ValidatesTextBeforeConfirmation(engine, a, "A");
        await WriteAsync_ValidatesTextBeforeConfirmation(engine, b, "B");
        Equal((ushort)0, b.Words[200]);
    }

    /// <summary>生产宿主使用相同的 Device、Tag 和 PointAction 声明。</summary>
    private static void AddDevice(HmiSettings settings, string id, int port, string mode)
    {
        var d = Station(port, mode, Point("Level", "D100"), Point("Limit", "D101", access: "ReadWrite"));
        d.Id = id;
        d.Tags.Add(new() { Id = "Batch", Address = "D110", Type = "String", Access = "ReadWrite", WordCount = 4 });
        settings.Devices.Add(d);
        settings.Actions.Add(new() { Id = $"Set{id}", Target = $"{id}.Limit", Function = "Multiply", Args = "$input,10" });
        settings.Actions.Add(new() { Id = $"Batch{id}", Target = $"{id}.Batch", InputType = "String" });
    }

    /// <summary>实际检查引擎的写入状态，不能把通信应答当作独立回读。</summary>
    private static async Task WriteAsync_ConfirmAndReadback(HmiEngine engine, FixtureStation station, string id)
    {
        var draft = engine.Preview($"Set{id}", 85.5m);
        Equal(WriteState.NotSent, (await engine.SubmitAsync(draft, false)).State);
        Equal(0, station.WriteCount);
        var result = await engine.SubmitAsync(engine.Preview($"Set{id}", 85.5m), true);
        Equal(WriteState.Readback, result.State);
        Equal((ushort)855, station.Words[101]);
        Equal(1, station.WriteCount);
    }

    /// <summary>冻结前保留文本容量声明，预览超限批号不能产生任何命令。</summary>
    private static async Task WriteAsync_ValidatesTextBeforeConfirmation(HmiEngine engine, FixtureStation station, string id)
    {
        bool refused = false;
        try { engine.Preview($"Batch{id}", "批号123"); }
        catch (FormatException) { refused = true; }
        Equal(true, refused);
        Equal(1, station.WriteCount);
        var result = await engine.SubmitAsync(engine.Preview($"Batch{id}", "批号01"), true);
        Equal(WriteState.Readback, result.State);
        Equal("批号01", engine.Snapshot[$"{id}.Batch"].Value);
        Equal(2, station.WriteCount);
    }
}
