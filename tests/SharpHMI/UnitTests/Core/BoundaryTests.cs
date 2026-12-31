using Microsoft.Extensions.DependencyInjection;
using Mugu.SharpHMI;
using Mugu.SharpHMI.Slave;

/// <summary>用可重复的输入对照时间边界、插件隔离和未知结果处理。</summary>
internal static partial class Program
{
    /// <summary>只写点不会轮询，没有读取证据时必须明确核对外部反馈。</summary>
    private static async Task WriteOnly_LostResponse_RequiresIndependentEvidence()
    {
        using var slave = new ModbusSlave();
        await using var app = new Composition(Plugins);
        var settings = Settings(1, slave.Port);
        settings.Devices[0].Driver = "Memory";
        settings.Devices[1].Tags[2].Access = "WriteOnly";
        await using var h = app.Create(settings);
        h.Start();
        await Until(() => h.Snapshot["B.Level"].IsGood);
        var first = await h.SubmitAsync(h.Preview("Set", bit: "B.Run"), true);
        Check(first.State == WriteState.Acknowledged && slave.Coils[20]);
        slave.DropNextWriteResponse = true;
        var result = await h.SubmitAsync(h.Preview("Reset", bit: "B.Run"), true);
        Check(result.State == WriteState.Unknown && h.RequiresReview("B.Run"));
        Check(!h.Reconcile("B.Run", 0));
        Throws(() => h.ReconcileWriteOnly("B.Run", ""));
        Check(h.ReconcileWriteOnly("B.Run", "已核对从站断开反馈") && !h.RequiresReview("B.Run"));
    }

    /// <summary>主动采集 B 站，确保 A 站单调时钟刻度固定，不依赖系统调度精度。</summary>
    private static async Task Refresh_SkewAndPluginException_InvalidatesOnlyConsumers()
    {
        var clock = new Clock();
        await using var app = new Composition(Plugins, s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            s.AddSingleton<IPointFunction>(new Failing());
        });
        var settings = Settings(1, 2);
        settings.Devices.ForEach(x => { x.Driver = "Memory"; x.PollIntervalMs = 30000; });
        settings.Calculations.Add(new() { Id = "Faulty", Function = "Faulty", Args = "A.Level" });
        await using var h = app.Create(settings);
        h.Start();
        await Until(() => h.Snapshot["Calc.Delta"].IsGood);
        Check(!h.Snapshot["Calc.Faulty"].IsGood);
        clock.Ms = 300;
        await h.SubmitAsync(h.Preview("Limit", 79), true);
        Check(h.Snapshot["Calc.Delta"].IsGood);
        clock.Ms++;
        await h.SubmitAsync(h.Preview("Limit", 81), true);
        Check(!h.Snapshot["Calc.Delta"].IsGood && h.Snapshot["Calc.B"].IsGood);
    }

    /// <summary>无效清单不会载入插件文件。</summary>
    private static void ValidateManifest_MissingDuplicateAndCycle_StopsRegistration()
    {
        var dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N")));
        var manifest = Path.Combine(dir.FullName, "bad.hmi.json");
        var duplicate = Path.Combine(dir.FullName, "copy.hmi.json");
        try
        {
            foreach (var raw in new[]
            {
                """{"Id":"a","Contract":2,"Assembly":"a.dll","Requires":[]}""",
                """{"Id":"a","Contract":1,"Assembly":"a.dll","Requires":["b"]}""",
                """{"Id":"a","Contract":1,"Assembly":"a.dll","Requires":["a"]}"""
            })
            {
                File.WriteAllText(manifest, raw);
                try { Composition.Discover(new ServiceCollection(), dir.FullName); }
                catch (InvalidDataException) { continue; }
                throw new InvalidOperationException("错误清单未拒绝");
            }
            File.Copy(manifest, duplicate);
            Throws(() => Composition.Discover(new ServiceCollection(), dir.FullName));
        }
        finally { File.Delete(manifest); File.Delete(duplicate); dir.Delete(); }
    }

    /// <summary>到协议边界仍保留原始 CLR 类型。</summary>
    private static void Validate_TypesAndRanges_NoRounding()
    {
        Check(PointValues.ConvertTo(ushort.MaxValue, "UInt16") is ushort.MaxValue);
        Check(PointValues.ConvertTo(ulong.MaxValue, "UInt64") is ulong.MaxValue);
        Check(PointValues.ConvertTo("0.25", "Float32") is 0.25f);
        Check(PointValues.ConvertTo("0.25", "Float64") is 0.25d);
        Throws(() => PointValues.ConvertTo("1.5", "Int32"));
    }

    /// <summary>模拟第三方运算异常，其他计算仍应可用。</summary>
    private sealed class Failing : IPointFunction
    {
        public string Id => "Faulty";
        public int Arity => 1;
        /// <summary>每次求值失败。</summary>
        public object Evaluate(IReadOnlyList<object> arguments) => throw new ArithmeticException("模拟失败");
    }
}
