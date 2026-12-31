using System.Runtime.CompilerServices;

namespace Mugu.SharpHMI.ModbusTests;

/// <summary>断言失败时保留用例和原始调用位置，避免依赖外部测试宿主。</summary>
internal static class Assert
{
    public static int Count { get; private set; }

    /// <summary>验证结果同时检查数据类型，避免整数被装箱为 double。</summary>
    public static void Equal(object expected, object? actual, [CallerArgumentExpression(nameof(actual))] string? site = null)
    {
        if (!expected.Equals(actual)) throw new InvalidOperationException($"{site} 预期 {expected}，实际 {actual}。");
        Count++;
    }

    /// <summary>以人工给定十六进制向量核对整段报文。</summary>
    public static void Bytes(string expected, byte[] actual) => Equal(expected.Replace(" ", ""), Convert.ToHexString(actual));

    /// <summary>区分协议拒绝、链路故障和数据验证失败。</summary>
    public static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T ex) { Count++; return ex; }
        throw new InvalidOperationException($"同步调用没有抛出 {typeof(T).Name}。");
    }

    /// <summary>异步调用必须观察实际任务结果。</summary>
    public static async Task<T> Fails<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T ex) { Count++; return ex; }
        throw new InvalidOperationException($"异步调用没有抛出 {typeof(T).Name}。");
    }

    /// <summary>每例显式指向回环测试端口。默认测试不能写入。</summary>
    public static Device Local(int port, params Tag[] tags)
    {
        var device = new Device { Id = "本机验收", Port = port, TimeoutMs = 750 };
        device.Tags.AddRange(tags);
        return device;
    }

    /// <summary>简化四区点表配置，保留真实设备与点位写权限两层限制。</summary>
    public static Tag Point(string id, int offset = 0, string area = "HoldingRegister",
        string type = "UInt16", string access = "ReadOnly")
        => new() { Id = id, Offset = offset, Area = area, Type = type, Access = access };
}
