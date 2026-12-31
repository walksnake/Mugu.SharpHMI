namespace Mugu.SharpHMI.Native;

/// <summary>仅用于确定尚未发布提交标志的传输失败。连接仍须丢弃。</summary>
internal sealed class PreparationException(Exception cause) : IOException("命令尚未提交。" + cause.Message, cause);

/// <summary>只有具备独立按位事务的驱动才能注册该能力，禁止以整字覆盖代替。</summary>
internal interface IWordBitWriter
{
    string ReservedTarget { get; }

    /// <summary>由站锁保护，沿用本次请求号及超时预算。</summary>
    Task<DriverWrite> WriteAsync(INativeWire wire, NativeAddress address, bool value, Guid id, CancellationToken token);
}
