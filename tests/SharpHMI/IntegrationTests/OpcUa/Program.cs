using System.Reflection;
using System.Runtime.CompilerServices;
using Mugu.SharpHMI;
using Mugu.SharpHMI.OpcUa;
using Mugu.SharpHMI.TestFixtures.OpcUa;

namespace OpcUaTests;

/// <summary>以本机独立服务器和 SDK 替身执行 OPC UA 专项测试。</summary>
internal static class Program
{
    /// <summary>每个集成用例都独立启动并回收本机端点，无需固定端口、全局证书或现场设备。</summary>
    private static async Task<int> Main(string[] args)
    {
        var tests = typeof(Program).Assembly.GetTypes().Where(t => t.Name.EndsWith("Cases"))
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public))
            .Where(m => args.Length == 0 || args.Any(a => m.Name.Contains(a))).ToArray();
        int failed = 0;
        foreach (var test in tests)
        {
            try
            {
                if (test.Invoke(null, null) is Task task) await task;
                Console.WriteLine($"通过 {test.Name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"失败 {test.Name} {ex.GetBaseException()}");
            }
        }
        Console.WriteLine($"OPC UA 专项共 {tests.Length} 项，通过 {tests.Length - failed} 项，失败 {failed} 项。");
        return failed == 0 && tests.Length != 0 ? 0 : 1;
    }

    /// <summary>表达式只用于定位断言，不输出实际用户凭据。</summary>
    internal static void Check(bool valid, [CallerArgumentExpression(nameof(valid))] string? message = null)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    /// <summary>拒绝路径必须抛出精确约定的错误类型。</summary>
    internal static async Task<T> ThrowsAsync<T>(Func<Task> test) where T : Exception
    {
        try { await test(); }
        catch (T expected) { return expected; }
        throw new InvalidOperationException($"未得到预期的 {typeof(T).Name}");
    }

    /// <summary>默认配置采用订阅。写入只对示例 Limit 节点显式开放。</summary>
    internal static Device Settings(UaStation station, params Tag[] extra)
    {
        var device = new Device
        {
            Id = "Plant", Driver = "OpcUa", AllowWrites = true, PollIntervalMs = 50, Tags =
            {
                new Tag { Id = "Level", Address = "s=Level" },
                new Tag { Id = "Limit", Address = "s=Limit", Access = "ReadWrite" }
            }
        };
        device.Tags.AddRange(extra);
        station.Configure(device);
        return device;
    }

    /// <summary>与应用一样通过公开提供者构建设备。</summary>
    internal static OpcUaDriver Create(Device device, IOpcUaCredentials? source = null) =>
        (OpcUaDriver)new OpcUaProvider(source).Create(device);

    /// <summary>提取唯一对应的样本，重复或缺失都会失败。</summary>
    internal static DriverSample Sample(this DriverBatch batch, string id) => batch.Samples.Single(s => s.Id == id);

    /// <summary>显式带上当前会话代次。</summary>
    internal static Task<DriverWrite> Write(this OpcUaDriver driver, Tag tag, object value, long? epoch = null) =>
        driver.WriteOnceAsync(tag, value, epoch ?? driver.Epoch, Guid.NewGuid(), default);

    /// <summary>手工请求一次完整基线。</summary>
    internal static Task<DriverBatch> Read(this OpcUaDriver driver, ReadIntent intent = ReadIntent.Baseline) =>
        driver.AcquireAsync(intent, null, default);
}
