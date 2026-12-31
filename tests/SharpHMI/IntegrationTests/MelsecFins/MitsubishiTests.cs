namespace Mugu.SharpHMI.MelsecFinsTests;

/// <summary>三菱专用向量、四种帧与设备规格组合及报文校验。</summary>
internal static class MitsubishiTests
{
    /// <summary>互操作用例只使用独立实现的本机服务端。</summary>
    public static async Task RunAsync()
    {
        Create_InvalidAddress_Rejects();
        await ExchangeAsync_M1ToM6_MatchesManualVectors();
        foreach (var frame in new[] { "3E", "4E" })
        {
            await ReadAsync_FrameAndDeviceSpec_PreservesBitOrder(frame, false);
            await ReadAsync_FrameAndDeviceSpec_PreservesBitOrder(frame, true);
        }
        await ReadAsync_MalformedResponse_DiscardsConnection();
        await WriteAsync_HighNumber_UsesAllAddressBytes();
    }

    /// <summary>不能猜测设备号进制、越界设备和字内写。</summary>
    private static void Create_InvalidAddress_Rejects()
    {
        foreach (var tag in new[]
        {
            Point("A", "D1.16", "Bool"), Point("A", "D1.2", "Bool", "ReadWrite"),
            Point("A", "D16777215", "Int32"), Point("A", "M1"), Point("A", "D10", "Bool"),
            Point("A", "X20", "Bool", "ReadWrite"), Point("A", "XG1", "Bool"),
            Point("A", "MA1", "Bool"), Point("A", "FX10", "Bool"), Point("A", "M0.3", "Bool")
        }) Reject(() => Driver(Station(5010, "McTcp", tag)));
        foreach (var (name, value) in new[] { ("Frame", "1E"), ("DeviceSpec", "FX"), ("ModuleIo", "0x10000"),
                     ("Network", "256"), ("Station", "-1"), ("ModuleStation", "256"), ("MaxBits", "0") })
        {
            var device = Station(5010, "SlmpTcp", Point("D", "D0"));
            Option(device, name, value);
            Reject(() => Driver(device));
        }
        var invalid = Station(5010, "McTcp", Point("D", "D0"));
        invalid.TimeoutMs = 250;
        Reject(() => Driver(invalid));
    }

    /// <summary>前四个向量经独立站收发，后两例固定 4E 序号逐字节复核。</summary>
    private static async Task ExchangeAsync_M1ToM6_MatchesManualVectors()
    {
        await using var server = new MitsubishiSlave();
        server.Words[100] = 0x1234;
        var tag = Point("值", "D100", access: "ReadWrite");
        var device = Station(server.Port, "McTcp", tag);
        device.Options.Single().Value = "16";
        device.TimeoutMs = 5000;
        await using var driver = Driver(device);
        Equal((ushort)0x1234, (await driver.ReadAsync(default))["值"]);
        Hex("50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 64 00 00 A8 01 00", server.LastRequest);
        Hex("D0 00 00 FF FF 03 00 04 00 00 00 34 12", server.LastResponse);
        await driver.WriteAsync(tag, (ushort)0x1234, default);
        Hex("50 00 00 FF FF 03 00 0E 00 10 00 01 14 00 00 64 00 00 A8 01 00 34 12", server.LastRequest);
        Hex("D0 00 00 FF FF 03 00 02 00 00 00", server.LastResponse);
        var frame = new McFrame(true, false, 16, [0, 255, 255, 3, 0]);
        Hex("54 00 34 12 00 00 00 FF FF 03 00 0C 00 10 00 01 04 01 00 64 00 00 90 03 00",
            frame.Request(0x1234, 0x90, true, 100, 3, []));
        var m6 = Convert.FromHexString("D4003412000000FFFF0300040000001010");
        Equal(4, frame.Size(m6.AsSpan(0, 13), 0x1234));
        Hex("01 00 01", McFrame.UnpackBits(m6.AsSpan(15), 3));
    }

    /// <summary>奇数位按高半字节开始，十六进制设备编号与十进制地址相互独立。</summary>
    private static async Task ReadAsync_FrameAndDeviceSpec_PreservesBitOrder(string frame, bool extended)
    {
        await using var server = new MitsubishiSlave();
        server.Bits[100] = server.Bits[102] = server.Inputs[32] = true;
        server.Words[100] = 0x8000;
        var output = Point("输出", "Y2F", "Bool", "ReadWrite");
        var device = Station(server.Port, frame == "3E" ? "McTcp" : "SlmpTcp", Point("M0", "M100", "Bool"),
            Point("M1", "M101", "Bool"), Point("M2", "M102", "Bool"), Point("X", "X20", "Bool"),
            Point("D", "D100.15", "Bool"), output);
        Option(device, "Frame", frame);
        Option(device, "DeviceSpec", extended ? "IqR" : "QCompatible");
        Option(device, "ModuleIo", "0x02FE");
        await using var driver = Driver(device);
        server.NextFault = FixtureFault.Split;
        var data = await driver.ReadAsync(default);
        Equal(true, data["M0"]);
        Equal(false, data["M1"]);
        Equal(true, data["M2"]);
        Equal(true, data["X"]);
        Equal(true, data["D"]);
        Equal(4, server.ReadCount);
        Equal(DriverWriteState.Acknowledged, (await Send(driver, output, true)).State);
        Equal(true, server.Outputs[47]);
        Equal((byte)0x10, server.LastRequest[^1]);
        Equal((byte)(extended ? 3 : 1), server.LastRequest[frame == "3E" ? 13 : 17]);
        Equal((byte)0xfe, server.LastRequest[frame == "3E" ? 4 : 8]);
    }

    /// <summary>坏长度、路由、序号和位数据都不能刷新有效样本，下一次读创建新会话。</summary>
    private static async Task ReadAsync_MalformedResponse_DiscardsConnection()
    {
        await using var server = new MitsubishiSlave();
        var device = Station(server.Port, "SlmpTcp", Point("位", "M1", "Bool"));
        Option(device, "Frame", "4E");
        await using var driver = Driver(device);
        foreach (var bad in new[] { FixtureFault.WrongSequence, FixtureFault.Reserved, FixtureFault.WrongRoute,
                     FixtureFault.BadLength, FixtureFault.BadData })
        {
            long epoch = driver.Epoch;
            server.NextFault = bad;
            await Fault<InvalidDataException>(() => driver.ReadAsync(default));
            Equal(true, driver.Epoch > epoch);
            Equal(false, (await driver.ReadAsync(default))["位"]);
        }
    }

    /// <summary>长设备号超出三字节边界，避免被静默截断成邻区用户地址。</summary>
    private static async Task WriteAsync_HighNumber_UsesAllAddressBytes()
    {
        await using var server = new MitsubishiSlave();
        var tag = Point("高位", "D305419896", access: "ReadWrite");
        var device = Station(server.Port, "McTcp", tag);
        Option(device, "DeviceSpec", "IqR");
        await using var driver = Driver(device);
        await driver.ReadAsync(default);
        Equal(DriverWriteState.Acknowledged, (await Send(driver, tag, 0x1234)).State);
        Hex("500000FFFF0300100001000114020078563412A80001003412", server.LastRequest);
        Equal((ushort)0x1234, server.Words[0x12345678]);
        Equal((ushort)0, server.Words[0x345678]);
        Equal("D:4886718336:16", driver.TargetKey(tag));
    }
}
