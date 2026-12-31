using Mugu.SharpHMI.Modbus.Transport;

namespace Mugu.SharpHMI.ModbusTests;

/// <summary>分别覆盖串口配置、标准校验向量和真实 TCP 透传。物理串口仍需硬件复验。</summary>
internal static class RtuTests
{
    /// <summary>仅进行有界的本地串行协议测试。</summary>
    public static async Task VerifyAsync()
    {
        Packet_KnownCrc_VerifiesWireOrder();
        await CreateAsync_SharedPort_RejectsConflictingSettings();
        await TransferAsync_TransparentBridge_ChecksStationAndCrc();
        await TransferAsync_MultipleStations_SerializesAndRecovers();
        await TransferAsync_CancelQueuedWrite_DoesNotSend();
    }

    /// <summary>固定 RTU 向量来自标准读请求，不使用本机模拟站生成预期值。</summary>
    private static void Packet_KnownCrc_VerifiesWireOrder()
    {
        Bytes("01 03 00 00 00 0A C5 CD", RtuPacket.Request(1, [3, 0, 0, 0, 10]));
        Equal((ushort)0x4b37, RtuPacket.Crc("123456789"u8));
        Equal(5, RtuPacket.Size([1, 0x83, 2], 1, 3));
        Equal(8, RtuPacket.Size([1, 16, 0], 1, 16));
        Equal(255, RtuPacket.Size([1, 3, 250], 1, 3));
        Throws<InvalidDataException>(() => RtuPacket.Size([1, 3, 251], 1, 3));
        Throws<InvalidDataException>(() => RtuPacket.Payload([1, 3, 0, 0, 0, 10, 0xc5, 0]));
    }

    /// <summary>不打开物理设备，确认端口引用计数、串口参数和站号限制。</summary>
    private static async Task CreateAsync_SharedPort_RejectsConflictingSettings()
    {
        var provider = new ModbusProvider();
        var device = new Device { Driver = "ModbusRtu", PortName = "COM_TEST" };
        var slow = Endpoint.From(device);
        Equal(5, slow.CharacterGap(true));
        Equal(2, slow.CharacterGap(false));
        await using var first = provider.Create(device);
        device.UnitId = 2;
        await using var second = provider.Create(device);
        device.BaudRate = 115200;
        var fast = Endpoint.From(device);
        Equal(2, fast.CharacterGap(true));
        Equal(1, fast.CharacterGap(false));
        Throws<DriverRejectedException>(() => provider.Create(device));
        await first.DisposeAsync();
        Throws<DriverRejectedException>(() => provider.Create(device));
        await second.DisposeAsync();
        await using var different = provider.Create(device);
        device.UnitId = 0;
        Throws<DriverRejectedException>(() => provider.Create(device));
        device.UnitId = 248;
        Throws<DriverRejectedException>(() => provider.Create(device));
    }

    /// <summary>透传分包、错误 CRC 和错误站号不影响后续明确请求。</summary>
    private static async Task TransferAsync_TransparentBridge_ChecksStationAndCrc()
    {
        using var slave = new ModbusSlave(rtu: true);
        var tag = Point("值", access: "ReadWrite");
        var device = Local(slave.Port, tag);
        device.AllowWrites = true;
        device.Driver = "ModbusRtuOverTcp";
        await using var driver = new ModbusProvider().Create(device);
        slave.NextFault = SlaveFault.Split;
        await driver.WriteAsync(tag, 855, default);
        Equal((ushort)855, (await driver.ReadAsync(default))["值"]);
        slave.NextFault = SlaveFault.WrongCrc;
        await Fails<InvalidDataException>(() => driver.ReadAsync(default));
        slave.NextFault = SlaveFault.WrongUnit;
        await Fails<InvalidDataException>(() => driver.ReadAsync(default));
        slave.NextFault = SlaveFault.RejectAddress;
        await Fails<ModbusRejectedException>(() => driver.ReadAsync(default));
        Equal((ushort)855, (await driver.ReadAsync(default))["值"]);
        Equal(1, slave.WriteCount);
    }

    /// <summary>同一网关并发发起多个站的请求，丢帧后下一站仍能取得自己的数据。</summary>
    private static async Task TransferAsync_MultipleStations_SerializesAndRecovers()
    {
        using var gateway = new ModbusSlave(rtu: true);
        gateway.Holdings[0] = 72;
        gateway.AddUnit(2).Holdings[0] = 485;
        var provider = new ModbusProvider();
        var device = Local(gateway.Port, Point("液位"));
        device.Driver = "ModbusRtuOverTcp";
        device.TimeoutMs = 180;
        await using var a = provider.Create(device);
        device.UnitId = 2;
        await using var b = provider.Create(device);
        var batch = Enumerable.Range(0, 12).Select(i => (i % 2 == 0 ? a : b).ReadAsync(default));
        var snapshots = await Task.WhenAll(batch);
        for (int i = 0; i < snapshots.Length; i++) Equal((ushort)(i % 2 == 0 ? 72 : 485), snapshots[i]["液位"]);
        Equal(1, gateway.ConnectionCount);
        gateway.NextFault = SlaveFault.Drop;
        var stalled = a.ReadAsync(default);
        var next = b.ReadAsync(default);
        await Fails<TimeoutException>(() => stalled);
        Equal((ushort)485, (await next)["液位"]);
        await a.DisposeAsync();
        Equal((ushort)485, (await b.ReadAsync(default))["液位"]);
        Equal(2, gateway.ConnectionCount);
    }

    /// <summary>一个站阻塞时取消第二个站的排队写入，剩余读请求必须仍能继续。</summary>
    private static async Task TransferAsync_CancelQueuedWrite_DoesNotSend()
    {
        using var gateway = new ModbusSlave(rtu: true);
        gateway.AddUnit(2).Holdings[0] = 55;
        var tag = Point("试验", access: "ReadWrite");
        var device = Local(gateway.Port, tag);
        device.Driver = "ModbusRtuOverTcp";
        device.AllowWrites = true;
        device.TimeoutMs = 220;
        var provider = new ModbusProvider();
        await using var first = provider.Create(device);
        device.UnitId = 2;
        await using var second = provider.Create(device);
        gateway.NextFault = SlaveFault.Drop;
        var slow = first.ReadAsync(default);
        using var cancel = new CancellationTokenSource();
        var write = second.WriteAsync(tag, 777, cancel.Token);
        cancel.Cancel();
        await Fails<DriverRejectedException>(() => write);
        await Fails<TimeoutException>(() => slow);
        Equal((ushort)55, (await second.ReadAsync(default))[tag.Id]);
        Equal(0, gateway.WriteCount);
    }
}
