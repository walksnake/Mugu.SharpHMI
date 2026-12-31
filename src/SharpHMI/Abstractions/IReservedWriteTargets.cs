namespace Mugu.SharpHMI;

/// <summary>驱动占用的命令区参与物理写区间检查，防止别的逻辑站将它注册为普通点。</summary>
public interface IReservedWriteTargets
{
    IEnumerable<string> ReservedTargets { get; }
}
