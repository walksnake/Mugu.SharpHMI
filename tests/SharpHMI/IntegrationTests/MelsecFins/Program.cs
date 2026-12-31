global using Mugu.SharpHMI.Fins;
global using Mugu.SharpHMI.Mitsubishi;
global using Mugu.SharpHMI.TestFixtures.MelsecFins;
global using static Mugu.SharpHMI.MelsecFinsTests.Verify;
using System.Runtime.CompilerServices;

namespace Mugu.SharpHMI.MelsecFinsTests;

/// <summary>命令行工具只运行指定的本地协议验收分组。</summary>
internal static class Program
{
    /// <summary>输出仅为验收报告，断言失败自动返回非零状态。</summary>
    public static async Task Main(string[] args)
    {
        Dictionary<string, Func<Task>> groups = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Mitsubishi"] = MitsubishiTests.RunAsync,
            ["WordBit"] = WordBitTests.RunAsync,
            ["Fins"] = FinsTests.RunAsync,
            ["Shared"] = SharedTests.RunAsync,
            ["Engine"] = EngineTests.RunAsync
        };
        foreach (var name in args.Length == 0 ? groups.Keys.ToArray() : args)
        {
            int before = Count;
            await groups[name]();
            Console.WriteLine($"{name} 通过 {Count - before} 个断言。");
        }
    }
}

/// <summary>所有模拟端独立分配回环端口，测试不依赖外部设备。</summary>
internal static class Verify
{
    public static int Count { get; private set; }

    /// <summary>值和类型均需匹配。</summary>
    public static void Equal(object expected, object? actual, [CallerArgumentExpression(nameof(actual))] string? site = null)
    {
        if (!expected.Equals(actual)) throw new InvalidOperationException($"{site} 预期 {expected}，实际 {actual}。");
        Count++;
    }

    /// <summary>用手工向量核对完整报文。</summary>
    public static void Hex(string bytes, byte[] actual) => Equal(bytes.Replace(" ", ""), Convert.ToHexString(actual));

    /// <summary>启动前配置错误不得触发连接。</summary>
    public static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { Count++; return; }
        throw new InvalidOperationException("非法配置未被拒绝。");
    }

    /// <summary>异步失败必须保留预期的故障类型。</summary>
    public static async Task Fault<T>(Func<Task> work) where T : Exception
    {
        try { await work(); }
        catch (T) { Count++; return; }
        throw new InvalidOperationException($"未收到预期异常 {typeof(T).Name}。");
    }

    /// <summary>点表仅声明原生地址。</summary>
    public static Tag Point(string id, string address, string type = "UInt16", string access = "ReadOnly")
        => new() { Id = id, Address = address, Type = type, Access = access };

    /// <summary>固定目标是本机测试站，限制每次请求等待时间。</summary>
    public static Device Station(int port, string mode, params Tag[] tags)
    {
        var d = new Device { Id = "Test", Host = "127.0.0.1", Driver = mode, Port = port, TimeoutMs = 750, AllowWrites = true };
        d.Tags.AddRange(tags);
        if (mode == "FinsUdp")
        {
            Option(d, "SourceNode", "10");
            Option(d, "DestinationNode", "20");
            Option(d, "LocalAddress", "127.0.0.1");
            Option(d, "LocalPort", "0");
        }
        else Option(d, "MonitorTicks", "1");
        return d;
    }

    /// <summary>保留重复键，用于验证配置拒绝行为。</summary>
    public static void Option(Device device, string key, string value) => device.Options.Add(new() { Key = key, Value = value });

    /// <summary>由公开契约创建提供者，附带注入时钟。</summary>
    public static IDetailedPointDriver Driver(Device device, TimeProvider? time = null)
    {
        IDriverProvider provider = device.Driver == "FinsUdp" ? new FinsProvider(time) : new MitsubishiProvider(time);
        return (IDetailedPointDriver)provider.Create(device);
    }

    /// <summary>每次提交独立请求号，旧确认可显式传入过期代次。</summary>
    public static Task<DriverWrite> Send(IDetailedPointDriver driver, Tag tag, object value, long? epoch = null)
        => driver.WriteOnceAsync(tag, value, epoch ?? driver.Epoch, Guid.NewGuid(), default);
}
