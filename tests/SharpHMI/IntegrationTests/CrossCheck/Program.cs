using Mugu.SharpHMI;
using Mugu.SharpHMI.Fins;
using Mugu.SharpHMI.Mitsubishi;
using Mugu.SharpHMI.Modbus;
using Mugu.SharpHMI.S7;

namespace CrossCheck;

/// <summary>从公开提供者进入生产驱动，服务端由外部进程预置并独立核对。</summary>
internal static partial class Program
{
    /// <summary>每个场景由编排器单独启动，不接受可指定远程主机的参数。</summary>
    private static async Task Main(string[] args)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var port = int.Parse(args[1]);
        var token = limit.Token;
        switch (args[0])
        {
            case "S7": await SiemensAsync(port, token); break;
            case "Ua": await UaAsync(port, args[2], token); break;
            case "Ads": await AdsAsync(port, token); break;
            case "Fins": await OmronAsync(port, token); break;
            case "Modbus": await ModbusAsync(port, token); break;
            case "MC": await MitsubishiAsync(port, args[2], args[3], token); break;
            case "Lost": await LostReplyAsync(port, token); break;
            default: throw new ArgumentException("未定义的互操作场景");
        }
    }

    /// <summary>仅为本机新建站点设置访问许可。</summary>
    private static Device Station(string protocol, int? port, params (string Key, string Value)[] options)
    {
        var device = new Device { Driver = protocol, Host = "127.0.0.1", AllowWrites = true, TimeoutMs = 5000 };
        if (port.HasValue) device.Port = port.Value;
        foreach (var (key, value) in options) device.Options.Add(new() { Key = key, Value = value });
        return device;
    }

    /// <summary>测试只让明确列出的写目标可写。</summary>
    private static Tag Point(string name, string address, string type = "UInt16", bool writable = false) =>
        new() { Id = name, Address = address, Type = type, Access = writable ? "ReadWrite" : "ReadOnly" };

    /// <summary>验证值、质量与实际 .NET 类型，避免字符串格式化掩盖宽度问题。</summary>
    private static void Equal(DriverBatch batch, string id, object expected)
    {
        var sample = batch.Samples.Single(p => p.Id == id);
        if (!Equals(expected, sample.Value) || sample.Quality != PointQuality.Good)
            throw new InvalidDataException($"{id} 预期 {expected} ({expected.GetType().Name})，收到 {sample}");
    }

    /// <summary>只写一次，收到应答后再经同会话主动读取。</summary>
    private static async Task WriteAsync(IDetailedPointDriver driver, Tag tag, object value, CancellationToken token)
    {
        var epoch = driver.Epoch;
        driver.ValidateCandidate(tag, value);
        var result = await driver.WriteOnceAsync(tag, value, epoch, Guid.NewGuid(), token);
        if (result.State != DriverWriteState.Acknowledged) throw new IOException($"{tag.Id} 写入失败 {result}");
        var actual = await driver.AcquireAsync(ReadIntent.Verify, tag.Id, token);
        if (actual.Epoch != epoch) throw new IOException("回读期间改变连接");
        Equal(actual, tag.Id, value);
    }

    /// <summary>固定 DB 与标志区使用不同的值，防止把位地址误作字节偏移。</summary>
    private static async Task SiemensAsync(int port, CancellationToken token)
    {
        var device = Station("S7Classic", port, ("Cpu", "S71500"), ("Rack", "0"), ("Slot", "1"));
        device.Tags.AddRange([Point("Level", "DB1.DBW2", "UInt16", true), Point("Signed", "DB1.DBW4", "Int16"),
            Point("Real", "DB1.DBD6", "Float32", true), Point("Flag", "M4.3", "Bool", true),
            Point("DataBit", "DB1.DBX10.7", "Bool", true), Point("Denied", "DB99.DBW0"), Point("Outside", "DB1.DBW200")]);
        await using var driver = (IDetailedPointDriver)new S7Provider().Create(device);
        var data = await driver.AcquireAsync(ReadIntent.Baseline, null, token);
        Equal(data, "Level", (ushort)0x1234);
        Equal(data, "Signed", (short)-2);
        Equal(data, "Real", 1.25f);
        Equal(data, "Flag", false);
        Equal(data, "DataBit", true);
        Rejected(data, "Denied", "S7 0x0A");
        Rejected(data, "Outside", "S7 0x05");
        await WriteAsync(driver, device.Tags[0], (ushort)0xABCD, token);
        await WriteAsync(driver, device.Tags[2], -3.5f, token);
        await WriteAsync(driver, device.Tags[3], true, token);
        await WriteAsync(driver, device.Tags[4], false, token);
    }

    /// <summary>三菱 Q 和 iQ-R 的设备规格分别覆盖两种头部与奇数个位。</summary>
    private static async Task MitsubishiAsync(int port, string frame, string spec, CancellationToken token)
    {
        var device = Station(frame == "3E" ? "McTcp" : "SlmpTcp", port, ("Frame", frame), ("DeviceSpec", spec));
        device.Tags.AddRange([Point("Level", "D100", "UInt16", true), Point("Signed", "D101", "Int16"),
            Point("Real", "D102", "Float32", true), Point("Long", "D104", "UInt32", true), Point("First", "M17", "Bool"),
            Point("Flag", "M18", "Bool", true), Point("Last", "M19", "Bool"), Point("Hex", "X1A", "Bool")]);
        await using var driver = (IDetailedPointDriver)new MitsubishiProvider().Create(device);
        var data = await driver.AcquireAsync(ReadIntent.Baseline, null, token);
        Equal(data, "Level", (ushort)0x1234);
        Equal(data, "Signed", (short)-2);
        Equal(data, "Real", 1.25f);
        Equal(data, "Long", 0x11223344U);
        Equal(data, "First", true);
        Equal(data, "Flag", false);
        Equal(data, "Last", true);
        Equal(data, "Hex", true);
        await WriteAsync(driver, device.Tags[0], (ushort)0xABCD, token);
        await WriteAsync(driver, device.Tags[2], -3.5f, token);
        await WriteAsync(driver, device.Tags[3], 0x55667788U, token);
        await WriteAsync(driver, device.Tags[5], true, token);
    }

    /// <summary>VirtualPLC 在处理完写请求后断开，旧代次不能重发，新代次须读到已落地的值。</summary>
    private static async Task LostReplyAsync(int port, CancellationToken token)
    {
        var device = Station("SlmpTcp", port, ("Frame", "4E"), ("DeviceSpec", "IqR"));
        var tag = Point("Level", "D100", writable: true);
        device.Tags.Add(tag);
        await using var driver = (IDetailedPointDriver)new MitsubishiProvider().Create(device);
        var first = await driver.AcquireAsync(ReadIntent.Baseline, null, token);
        Equal(first, "Level", (ushort)0x1234);
        var lost = await driver.WriteOnceAsync(tag, (ushort)0xABCD, first.Epoch, Guid.NewGuid(), token);
        if (lost.State != DriverWriteState.Unknown) throw new InvalidDataException($"未报告未知结果 {lost}");
        var next = await driver.AcquireAsync(ReadIntent.Baseline, null, token);
        if (next.Epoch == first.Epoch) throw new InvalidDataException("断线后仍在使用旧代次");
        Equal(next, "Level", (ushort)0xABCD);
        var stale = await driver.WriteOnceAsync(tag, (ushort)9, first.Epoch, Guid.NewGuid(), token);
        if (stale.State != DriverWriteState.NotSent) throw new InvalidDataException($"旧代次写入未拦截 {stale}");
    }

    /// <summary>第三方模拟器将 W 映射到独立偏移，另一客户端按整个字核对第 15 位。</summary>
    private static async Task OmronAsync(int port, CancellationToken token)
    {
        var device = Station("FinsUdp", port, ("LocalAddress", "127.0.0.1"), ("LocalPort", "0"),
            ("SourceNode", "10"), ("DestinationNode", "20"), ("WordOrder", "LowFirst"));
        device.Tags.AddRange([Point("Level", "D100", "UInt16", true), Point("Signed", "D101", "Int16"),
            Point("Real", "D102", "Float32", true), Point("Long", "D104", "UInt32", true),
            Point("First", "W20.14", "Bool"), Point("Flag", "W20.15", "Bool", true),
            Point("Last", "W21.00", "Bool"), Point("Denied", "CIO200")]);
        await using var driver = (IDetailedPointDriver)new FinsProvider().Create(device);
        var data = await driver.AcquireAsync(ReadIntent.Baseline, null, token);
        Equal(data, "Level", (ushort)0x1234);
        Equal(data, "Signed", (short)-2);
        Equal(data, "Real", 1.25f);
        Equal(data, "Long", 0x11223344U);
        Equal(data, "First", true);
        Equal(data, "Flag", false);
        Equal(data, "Last", true);
        Rejected(data, "Denied", "0x1101");
        await WriteAsync(driver, device.Tags[0], (ushort)0xABCD, token);
        await WriteAsync(driver, device.Tags[2], -3.5f, token);
        await WriteAsync(driver, device.Tags[3], 0x55667788U, token);
        await WriteAsync(driver, device.Tags[5], true, token);
    }

    /// <summary>错误码必须与服务端预期一致，不能把断线误判为点位拒绝。</summary>
    private static void Rejected(DriverBatch batch, string id, string status)
    {
        var sample = batch.Samples.Single(p => p.Id == id);
        if (sample.Quality != PointQuality.Bad || sample.Value != null || sample.NativeStatus != status)
            throw new InvalidDataException($"{id} 预期拒绝 {status}，收到 {sample}");
    }

    /// <summary>旧协议直接经原有接口读写，第三方客户端复查零基地址与线圈。</summary>
    private static async Task ModbusAsync(int port, CancellationToken token)
    {
        var device = Station("ModbusTcp", port);
        device.Tags.AddRange([new() { Id = "Level", Offset = 100, Access = "ReadWrite" },
            new() { Id = "Long", Offset = 104, Type = "UInt32", WordOrder = "LowFirst", Access = "ReadWrite" },
            new() { Id = "Flag", Area = "Coil", Type = "Bool", Offset = 18, Access = "ReadWrite" }]);
        await using var driver = new ModbusProvider().Create(device);
        var values = await driver.ReadAsync(token);
        if (values["Level"] is not (ushort)0x1234 || values["Long"] is not 0x11223344U || values["Flag"] is not false)
            throw new InvalidDataException("Modbus 预置值不符");
        await driver.WriteAsync(device.Tags[0], (ushort)0xABCD, token);
        await driver.WriteAsync(device.Tags[1], 0x55667788U, token);
        await driver.WriteAsync(device.Tags[2], true, token);
    }
}
