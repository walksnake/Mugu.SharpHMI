using Mugu.SharpHMI;

internal static partial class Program
{
    /// <summary>不以默认回环地址和默认端口代替原生驱动的显式配置。</summary>
    private static async Task Create_InvalidOrMixedEndpoints_Rejects()
    {
        await RejectAsync(new Device());
        await RejectAsync(new Device { Host = "127.0.0.1" });
        await RejectAsync(new Device { Port = 502 });
        await RejectAsync(new Device { Host = "   ", Port = 502 });
        await RejectAsync(new Device { Host = "127.0.0.1", Port = 0 });
        await RejectAsync(new Device { Host = "127.0.0.1", Port = 65536 });
        await RejectAsync(new Device { Host = "127.0.0.1", Port = 502 }, false);
        await RejectAsync(new Device { Host = "127.0.0.1", Port = 502, UnitId = 1 });
        var mixed = Settings();
        mixed.Devices.Single().Tags[0].Offset = 0;
        await RejectAsync(mixed);
        var mixedBit = Settings();
        mixedBit.Devices.Single().Tags[1].Bit = 1;
        await RejectAsync(mixedBit);
        var missing = Settings();
        missing.Devices.Single().Tags[1].Address = "";
        await RejectAsync(missing);
        var stale = Settings(interval: 100, maxAge: 100);
        await RejectAsync(stale);
    }

    /// <summary>重复可写别名和跨站重叠区间必须在启动前拒绝，边界相邻可并存。</summary>
    private static async Task Create_ConflictingPhysicalWrites_Rejects()
    {
        var duplicate = Settings();
        duplicate.Devices[0].Tags.Add(new() { Id = "Alias", Address = "M:16:16", Access = "ReadWrite" });
        await RejectAsync(duplicate);
        var overlap = Settings();
        var second = Settings().Devices[0];
        second.Id = "B";
        second.Tags[1].Address = "M:31:1";
        overlap.Devices.Add(second);
        await RejectAsync(overlap);
        second.Tags[1].Address = "M:32:1";
        var clock = new TestClock();
        await using var accepted = Engine(overlap, new(new(clock)), clock);
        Check(accepted.Snapshot.Count == 5);
        var symbolic = Settings();
        symbolic.Devices[0].Tags[1].Address = "GVL.Limit";
        symbolic.Devices[0].Tags.Add(new() { Id = "Alias", Address = "GVL.Limit", Access = "WriteOnly" });
        await RejectAsync(symbolic);
    }

    /// <summary>驱动收到独立 JSON 快照，修改原始配置不能重定向已创建的会话。</summary>
    private static async Task Create_MutableOptions_FreezesFields()
    {
        var clock = new TestClock();
        var provider = new StubProvider(new(clock));
        var settings = Settings();
        await using var app = Engine(settings, provider, clock);
        var input = settings.Devices[0];
        input.Options[0].Value = "Changed";
        input.Tags[1].Options.Clear();
        input.Tags[1].Address = "M:80:16";
        var frozen = provider.Captured!;
        Check(frozen.Options.Single().Value == "Lab" && frozen.Tags[1].Options.Single().Value == "Native");
        Check(frozen.Tags[1].Address == "M:16:16" && !app.IsOnline("A"));
    }

    /// <summary>最小有效变量，确保拒绝原因来自端点检查。</summary>
    private static Task RejectAsync(Device device, bool hasEndpoint = true)
    {
        device.Id = "A";
        device.Driver = "Fixture";
        device.Tags.Add(new() { Id = "X", Address = "X" });
        return RejectAsync(new HmiSettings { Devices = { device } }, hasEndpoint);
    }

    /// <summary>只接受配置阶段的参数错误，不把运行时异常当作通过。</summary>
    private static async Task RejectAsync(HmiSettings settings, bool hasEndpoint = true)
    {
        var clock = new TestClock();
        try { await using var app = Engine(settings, new(new(clock), hasEndpoint), clock); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("无效配置被接受。");
    }
}
