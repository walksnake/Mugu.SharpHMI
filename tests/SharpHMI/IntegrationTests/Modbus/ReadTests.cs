namespace Mugu.SharpHMI.ModbusTests;

/// <summary>独立回环球环境测试真实 TCP 字节流、故障隔离和恢复。</summary>
internal static class ReadTests
{
    /// <summary>每例只操作自己动态分配的端口。</summary>
    public static async Task VerifyAsync()
    {
        await ReadAsync_FourAreas_PreservesWireValues();
        await ReadAsync_MalformedMbap_InvalidatesConnection();
        await ReadAsync_IllegalAddress_LeavesTransportUsable();
        await ReadAsync_DisconnectedStation_SecondStationStillWorks();
        await ReadAsync_StalledResponse_NewConnectionAfterTimeout();
    }

    /// <summary>不同地址区可有相同数字偏移，不得串用。</summary>
    private static async Task ReadAsync_FourAreas_PreservesWireValues()
    {
        using var slave = new ModbusSlave();
        slave.Coils[7] = true;
        slave.Coils[8] = true;
        slave.Discretes[21] = true;
        slave.Holdings[40] = 855;
        slave.Holdings[41] = 0x8000;
        slave.Inputs[40] = 72;
        var device = Local(slave.Port, Point("C1", 7, "Coil", "Bool"), Point("C2", 8, "Coil", "Bool"),
            Point("D", 21, "DiscreteInput", "Bool"), Point("HR", 40), Point("IR", 40, "InputRegister"),
            new Tag { Id = "Bit", Type = "Bool", Offset = 41, Bit = 15 });
        slave.NextFault = SlaveFault.Split;
        await using var driver = new ModbusProvider().Create(device);
        var result = await driver.ReadAsync(default);
        Equal(true, result["C1"]);
        Equal(true, result["C2"]);
        Equal(true, result["D"]);
        Equal(true, result["Bit"]);
        Equal((ushort)855, result["HR"]);
        Equal((ushort)72, result["IR"]);
        Equal(4, slave.ReadCount);
        Equal(1, slave.ConnectionCount);
    }

    /// <summary>非法帧不会被当作有效数据，下一次轮询才能重建链路。</summary>
    private static async Task ReadAsync_MalformedMbap_InvalidatesConnection()
    {
        using var slave = new ModbusSlave();
        await using var driver = new ModbusProvider().Create(Local(slave.Port, Point("值")));
        foreach (var fault in new[] { SlaveFault.WrongTransaction, SlaveFault.WrongUnit, SlaveFault.WrongProtocol,
            SlaveFault.WrongLength, SlaveFault.WrongFunction, SlaveFault.WrongByteCount })
        {
            slave.NextFault = fault;
            await Fails<InvalidDataException>(() => driver.ReadAsync(default));
            int current = slave.ConnectionCount;
            Equal((ushort)0, (await driver.ReadAsync(default))["值"]);
            Equal(current + 1, slave.ConnectionCount);
        }
    }

    /// <summary>站点返回异常码时保留细节并继续使用已有通道。</summary>
    private static async Task ReadAsync_IllegalAddress_LeavesTransportUsable()
    {
        using var slave = new ModbusSlave();
        await using var driver = new ModbusProvider().Create(Local(slave.Port, Point("值")));
        slave.NextFault = SlaveFault.RejectAddress;
        var error = await Fails<ModbusRejectedException>(() => driver.ReadAsync(default));
        Equal((byte)3, error.Function);
        Equal((byte)2, error.Code);
        await driver.ReadAsync(default);
        Equal(1, slave.ConnectionCount);
    }

    /// <summary>同一个提供者下的另一条通道不受故障影响。</summary>
    private static async Task ReadAsync_DisconnectedStation_SecondStationStillWorks()
    {
        using var a = new ModbusSlave();
        using var b = new ModbusSlave();
        var provider = new ModbusProvider();
        await using var first = provider.Create(Local(a.Port, Point("液位", 0, "InputRegister")));
        await using var second = provider.Create(Local(b.Port, Point("液位")));
        a.Inputs[0] = 72;
        b.Holdings[0] = 485;
        Equal((ushort)485, (await second.ReadAsync(default))["液位"]);
        b.Online = false;
        await Fails<IOException>(() => second.ReadAsync(default));
        Equal((ushort)72, (await first.ReadAsync(default))["液位"]);
        b.Online = true;
        b.Holdings[0] = 486;
        Equal((ushort)486, (await second.ReadAsync(default))["液位"]);
        Equal(1, a.ConnectionCount);
    }

    /// <summary>超时只结束当前操作，取消中的请求不能污染下一次结果。</summary>
    private static async Task ReadAsync_StalledResponse_NewConnectionAfterTimeout()
    {
        using var slave = new ModbusSlave();
        var device = Local(slave.Port, Point("值"));
        device.TimeoutMs = 180;
        await using var driver = new ModbusProvider().Create(device);
        slave.NextFault = SlaveFault.Drop;
        await Fails<TimeoutException>(() => driver.ReadAsync(default));
        await Fails<OperationCanceledException>(() => driver.ReadAsync(new CancellationToken(true)));
        Equal(1, slave.ReadCount);
        await driver.ReadAsync(default);
        Equal(2, slave.ConnectionCount);
    }
}
