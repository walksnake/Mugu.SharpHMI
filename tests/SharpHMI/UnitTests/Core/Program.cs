using Microsoft.Extensions.DependencyInjection;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Slave;

/// <summary>仅执行点表、插件、质量和双站回环写入检查，不调用仓库全量测试。</summary>
internal static partial class Program
{
    private static readonly string[] Plugins = ["Mugu.SharpHMI.Operations", "Mugu.SharpHMI.Modbus"];

    /// <summary>不依赖外部网络和 PLC，失败通过异常退出。</summary>
    private static async Task Main()
    {
        Resolve_VerifiedSubset_UsesInstalledAddresses();
        await Rules_ManagedActions_RejectBypassAndStaleInput();
        await Compute_IndependentPlugin_ScalesAndExpires();
        await Validate_CycleAndMalformedRules_Rejects();
        await Submit_DoubleConfirmAndDisconnect_NoReplay();
        await ConvertAndAuthorize_ChangedAfterPreview_Rejects();
        await WriteOnly_LostResponse_RequiresIndependentEvidence();
        await Refresh_SkewAndPluginException_InvalidatesOnlyConsumers();
        ValidateManifest_MissingDuplicateAndCycle_StopsRegistration();
        Validate_TypesAndRanges_NoRounding();
        Console.WriteLine("通过 · 插件发现、计算与过期、循环引用、双站读写、权限与断线无重放");
    }

    /// <summary>测试夹具用不同区域和各自独立的本机端口。</summary>
    private static HmiSettings Settings(int a, int b) => new()
    {
        Devices =
        {
            new Device { Id = "A", Port = a, PollIntervalMs = 40, Tags = { new Tag { Id = "Level", Area = "InputRegister" } } },
            new Device { Id = "B", Port = b, TimeoutMs = 400, PollIntervalMs = 45, AllowWrites = true,
                Tags = { new Tag { Id = "Level" }, new Tag { Id = "High", Offset = 40, Access = "ReadWrite", Minimum = 10, Maximum = 1000 },
                    new Tag { Id = "Run", Offset = 20, Access = "ReadWrite", Area = "Coil", Type = "Bool" } } }
        },
        Calculations =
        {
            new ComputedTag { Id = "Delta", Args = "A.Level,Calc.B", Function = "Subtract", MaxSkewMs = 300 },
            new ComputedTag { Id = "B", Args = "B.Level,10", Function = "Divide", MaxAgeMs = 1000 }
        },
        Actions = { new PointAction { Id = "Limit", Function = "Multiply", Target = "B.High", Args = "$input,10" } }
    };

    /// <summary>按钮预览和身份改变不得写设备。</summary>
    private static async Task ConvertAndAuthorize_ChangedAfterPreview_Rejects()
    {
        var user = new Policy();
        await using var app = new Composition(Plugins, s => s.AddSingleton<IWritePolicy>(user));
        var settings = Settings(1, 2);
        settings.Devices.ForEach(d => d.Driver = "Memory");
        await using var engine = app.Create(settings);
        engine.Start();
        await Until(() => engine.Snapshot["Calc.B"].IsGood);
        Throws(() => engine.Preview("Limit", "85.55"));
        Throws(() => engine.Preview("Limit", "101"));
        var pending = engine.Preview("Limit", 40);
        user.Allowed = false;
        Check((await engine.SubmitAsync(pending, true)).State == WriteState.NotSent);
        Throws(() => engine.Preview("Limit", "85.5"));
        Check(!engine.CanRequest("Limit"));
    }

    /// <summary>双站运行时注入真实 TCP 丢包并检查从站计数。</summary>
    private static async Task Submit_DoubleConfirmAndDisconnect_NoReplay()
    {
        using var a = new ModbusSlave();
        using var b = new ModbusSlave();
        a.Inputs[0] = 72;
        b.Holdings[0] = 485;
        b.Holdings[40] = 800;
        await using var app = new Composition(Plugins);
        await using var h = app.Create(Settings(a.Port, b.Port));
        h.Start();
        h.Start();
        await Until(() => h.Snapshot["Calc.Delta"].IsGood);
        Check(Equals(h.Snapshot["Calc.Delta"].Value, 23.5m));
        var cancel = h.Preview("Limit", 85.5m);
        Check((await h.SubmitAsync(cancel, false)).State == WriteState.NotSent && b.WriteCount == 0);
        var tickets = new[] { h.Preview("Limit", 85.5m), h.Preview("Limit", 85.5m) };
        object? pending = null;
        h.Completed += receipt => pending = h.PendingWrites.GetValueOrDefault(receipt.Target);
        var results = await Task.WhenAll(tickets.Select(ticket => h.SubmitAsync(ticket, true)));
        Check(Equals(pending, tickets[0].Value) && h.PendingWrites.Count == 0);
        Check(results.Count(r => r.State == WriteState.Readback) == 1 && b.WriteCount == 1 && b.Holdings[40] == 855);
        Check((await h.SubmitAsync(tickets[0], true)).State == WriteState.NotSent);
        Check((await h.SubmitAsync(h.Preview("Set", bit: "B.Run"), true)).State == WriteState.Readback && b.Coils[20]);
        Check((await h.SubmitAsync(h.Preview("Reset", bit: "B.Run"), true)).State == WriteState.Readback && !b.Coils[20]);
        await Faults(h, a, b);
    }

    /// <summary>未知结果解除锁定需要核对新的设备样本。</summary>
    private static async Task Faults(HmiEngine engine, ModbusSlave a, ModbusSlave b)
    {
        b.DropNextWriteResponse = true;
        var result = await engine.SubmitAsync(engine.Preview("Limit", 87), true);
        Check(result.State == WriteState.Unknown);
        await Until(() => engine.IsOnline("B") && engine.Snapshot["B.High"].IsGood);
        Check(!engine.CanRequest("Limit") && b.WriteCount == 4);
        Check(engine.Reconcile("B.High", engine.Snapshot["B.High"].Version));
        var old = engine.Preview("Limit", 80);
        b.Online = false;
        await Until(() => !engine.IsOnline("B"));
        a.Inputs[0] = 33;
        await Until(() => Convert.ToInt32(engine.Snapshot["A.Level"].Value) == 33);
        Check(!engine.Snapshot["Calc.Delta"].IsGood);
        b.Online = true;
        await Until(() => engine.Snapshot["Calc.Delta"].IsGood);
        Check((await engine.SubmitAsync(old, true)).State == WriteState.NotSent && b.WriteCount == 4);
    }

    /// <summary>动态加载独立程序集，模拟时钟直接推进，不进行长时间等待。</summary>
    private static async Task Compute_IndependentPlugin_ScalesAndExpires()
    {
        var clock = new Clock();
        var dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N")));
        const string file = "Mugu.SharpHMI.TestPlugin.dll";
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(dir.FullName, file));
            File.WriteAllText(Path.Combine(dir.FullName, "test.hmi.json"),
                """{"Id":"test","Contract":1,"Assembly":"Mugu.SharpHMI.TestPlugin.dll","Requires":[]}""");
            await using var app = new Composition(Plugins, s =>
            {
                Composition.Discover(s, dir.FullName);
                s.AddSingleton<TimeProvider>(clock);
            });
            await PluginPoints(app, clock);
        }
        finally
        {
            File.Delete(Path.Combine(dir.FullName, "test.hmi.json"));
            File.Delete(Path.Combine(dir.FullName, file));
            dir.Delete();
        }
    }

    /// <summary>独立模拟协议与内置内存站混合，函数按名称发现。</summary>
    private static async Task PluginPoints(Composition app, Clock clock)
    {
        var settings = Settings(1, 2);
        settings.Devices[0].Driver = "Other";
        settings.Devices[1].Driver = "Memory";
        settings.Devices.ForEach(d => d.PollIntervalMs = 30000);
        settings.Devices[1].Tags[0].Initial = "485";
        settings.Calculations.Add(new() { Id = "Volume", Function = "Double", Args = "A.Level" });
        settings.Calculations.Add(new() { Id = "Invalid", Function = "Divide", Args = "A.Level,0" });
        await using var h = app.Create(settings);
        h.Start();
        await Until(() => h.Snapshot["Calc.Delta"].IsGood);
        Check(Equals(h.Snapshot["Calc.Volume"].Value, 144m) && !h.Snapshot["Calc.Invalid"].IsGood);
        clock.Ms = 1000;
        h.CheckAge();
        Check(h.Snapshot["Calc.B"].IsGood);
        clock.Ms++;
        h.CheckAge();
        Check(!h.Snapshot["Calc.B"].IsGood && !h.Snapshot["Calc.Delta"].IsGood);
    }

    /// <summary>配置错误在首个网络请求之前失败。</summary>
    private static async Task Validate_CycleAndMalformedRules_Rejects()
    {
        await using var app = new Composition(Plugins);
        var settings = Settings(1, 2);
        settings.Calculations[1].Args = "Calc.Delta,2";
        Throws(() => app.Create(settings));
        settings.Devices[0].Id = "B";
        Throws(() => app.Create(settings));
        foreach (var type in new[] { "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Float32", "Float64" })
            Check(Convert.ToInt32(PointValues.ConvertTo(35, type)) == 35);
    }

    /// <summary>限定异步收敛时间，避免测试挂起。</summary>
    private static async Task Until(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(4500);
        while (!condition()) await Task.Delay(20, limit.Token);
    }

    /// <summary>失败直接中止用例，保留源码行。</summary>
    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("测试断言失败");
    }

    /// <summary>预期明确拒绝，其他异常继续上抛。</summary>
    private static void Throws(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException) { return; }
        throw new InvalidOperationException("预期拒绝");
    }

    /// <summary>独立控制单调刻度。</summary>
    private sealed class Clock : TimeProvider
    {
        public long Ms { get; set; }
        public override long TimestampFrequency => 1000;
        /// <summary>按毫秒返回。</summary>
        public override long GetTimestamp() => Ms;
    }

    /// <summary>模拟登录状态发生改变。</summary>
    private sealed class Policy : IWritePolicy
    {
        public bool Allowed { get; set; } = true;
        public string Operator => "operator";
        /// <summary>核对最新授权。</summary>
        public bool Authorize(string target, string action) => Allowed;
        /// <summary>确保审计收到有效请求号。</summary>
        public void Record(Guid requestId, string target, string status) => Check(requestId != Guid.Empty);
    }
}
