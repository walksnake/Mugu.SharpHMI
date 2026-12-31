global using Mugu.SharpHMI.Modbus;
global using Mugu.SharpHMI.Slave;
global using static Mugu.SharpHMI.ModbusTests.Assert;

namespace Mugu.SharpHMI.ModbusTests;

/// <summary>仅执行 Modbus 相关验收项，允许指定单组重跑。</summary>
internal static class Program
{
    /// <summary>标准输出为命令行验收工具的功能性结果。</summary>
    public static async Task Main(string[] args)
    {
        Dictionary<string, Func<Task>> groups = new(StringComparer.OrdinalIgnoreCase)
        {
            ["A14"] = AddressTests.VerifyAsync,
            ["A15"] = ReadTests.VerifyAsync,
            ["A16"] = WriteTests.VerifyAsync,
            ["A27"] = RtuTests.VerifyAsync
        };
        foreach (var id in args.Length == 0 ? groups.Keys.ToArray() : args)
        {
            int before = Count;
            await groups[id]();
            Console.WriteLine($"通过 {id}，{Count - before} 项断言。");
        }
    }
}
