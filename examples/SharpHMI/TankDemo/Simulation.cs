using Mugu.SharpHMI.Slave;

namespace TankDemo;

/// <summary>物理过程只修改从站内存，界面必须经由 TCP 读取。</summary>
internal sealed class Simulation : IDisposable
{
    internal ModbusSlave A { get; } = new();
    internal ModbusSlave B { get; } = new();
    private readonly Timer _timer;
    private int _step;
    internal volatile bool Cycle;

    /// <summary>默认保持文档中的确定性算例。</summary>
    internal Simulation()
    {
        A.Inputs[0] = 72;
        A.Holdings[30] = 60;
        B.Holdings[0] = 485;
        B.Holdings[40] = 800;
        B.Holdings[41] = 1;
        B.Holdings[70] = 0x5348;
        B.Holdings[71] = 0x2D30;
        B.Holdings[72] = 0x3031;
        B.Coils[22] = true;
        _timer = new Timer(Tick, null, 0, 100);
    }

    /// <summary>独立反馈有意滞后于写入回执。</summary>
    private void Tick(object? _)
    {
        B.Discretes[21] = B.Coils[20];
        A.Inputs[1] = B.Coils[22] ? A.Holdings[30] : (ushort)0;
        if (!Cycle || !B.Coils[22]) return;
        var a = Interlocked.Increment(ref _step) * 0.021;
        A.Inputs[0] = (ushort)Math.Round(60 + 23 * Math.Sin(a));
        B.Holdings[0] = (ushort)Math.Round(600 + 320 * Math.Sin(a * 1.3 - 1));
    }

    /// <summary>选取指定工况，保持足够长让报警延时可复核。</summary>
    internal void SetLevels(ushort level, ushort raw)
    {
        Cycle = false;
        A.Inputs[0] = level;
        B.Holdings[0] = raw;
    }

    /// <summary>仅关闭本示例创建的监听器。</summary>
    public void Dispose()
    {
        _timer.Dispose();
        A.Dispose();
        B.Dispose();
    }
}
