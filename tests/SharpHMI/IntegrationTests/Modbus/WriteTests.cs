namespace Mugu.SharpHMI.ModbusTests;

/// <summary>各类写入都通过独立模拟站核对执行次数与最终寄存器值。</summary>
internal static class WriteTests
{
    /// <summary>按正常、边界、失败、回执丢失路径测试。</summary>
    public static async Task VerifyAsync()
    {
        await WriteAsync_SingleCoilAndRegister_RoundTrips();
        await WriteAsync_ForceBatchAndLowWord_UsesDeclaredFunctions();
        await WriteBatchAsync_ContinuousBitsAndWords_UsesOneRequest();
        await WriteAsync_InsufficientAuthorityAndInvalidRange_NeverSends();
        await WriteAsync_LostAcknowledgement_DoesNotReplay();
        await WriteAsync_FalseEchoAndExplicitRejection_NoFallback();
        await WriteAsync_Utf8BatchNumber_RoundTripsAndClearsTail();
        await WriteAsync_AsciiBatchNumber_RejectsAmbiguousBytes();
        await CreateAsync_CrossDeviceAlias_RejectsOverlappingTarget();
        await WriteBatchAsync_ProtocolLimits_PreservesAllValues();
    }

    /// <summary>写请求与读回分离，不得悄悄增加写请求。</summary>
    private static async Task WriteAsync_SingleCoilAndRegister_RoundTrips()
    {
        using var slave = new ModbusSlave();
        var coil = Point("消音", 20, "Coil", "Bool", "ReadWrite");
        var limit = Point("上限", 40, access: "ReadWrite");
        var device = Local(slave.Port, coil, limit);
        device.AllowWrites = true;
        await using var driver = new ModbusProvider().Create(device);
        await driver.WriteAsync(coil, true, default);
        Bytes("05 00 14 FF 00", slave.LastRequest);
        Equal(true, slave.Coils[20]);
        await driver.WriteAsync(coil, false, default);
        Bytes("05 00 14 00 00", slave.LastRequest);
        Equal(false, slave.Coils[20]);
        await driver.WriteAsync(limit, 855m, default);
        Bytes("06 00 28 03 57", slave.LastRequest);
        Equal((ushort)855, slave.Holdings[40]);
        Equal((ushort)855, (await driver.ReadAsync(default))["上限"]);
        Equal(3, slave.WriteCount);
    }

    /// <summary>只写线圈不出现在轮询中，低字在前的浮点必须一次性提交。</summary>
    private static async Task WriteAsync_ForceBatchAndLowWord_UsesDeclaredFunctions()
    {
        using var slave = new ModbusSlave();
        var coil = Point("静音", 20, "Coil", "Bool", "WriteOnly");
        coil.WriteMode = "Multiple";
        var limit = Point("上限", 40, type: "Float32", access: "ReadWrite");
        var device = Local(slave.Port, coil, limit);
        device.WordOrder = "LowFirst";
        device.AllowedFunctions = "3,15,16";
        device.AllowWrites = true;
        await using var driver = new ModbusProvider().Create(device);
        await driver.WriteAsync(coil, true, default);
        Bytes("0F 00 14 00 01 01 01", slave.LastRequest);
        await driver.WriteAsync(limit, 85.5f, default);
        Bytes("10 00 28 00 02 04 00 00 42 AB", slave.LastRequest);
        Equal((ushort)0, slave.Holdings[40]);
        Equal((ushort)0x42ab, slave.Holdings[41]);
        var snapshot = await driver.ReadAsync(default);
        Equal(85.5f, snapshot["上限"]);
        Equal(1, snapshot.Count);
        Equal(1, slave.ReadCount);
        Equal(2, slave.WriteCount);
    }

    /// <summary>批量线圈跨过首字节边界，批量字数据按寄存器顺序写入。</summary>
    private static async Task WriteBatchAsync_ContinuousBitsAndWords_UsesOneRequest()
    {
        using var slave = new ModbusSlave();
        var bits = Enumerable.Range(0, 10).Select(i => Point($"C{i}", 20 + i, "Coil", "Bool", "ReadWrite")).ToArray();
        var first = Point("一", access: "ReadWrite");
        var second = Point("二", 1, access: "ReadWrite");
        var device = Local(slave.Port, [.. bits, first, second]);
        device.AllowWrites = true;
        await using var driver = (ModbusDriver)new ModbusProvider().Create(device);
        await driver.WriteBatchAsync(bits.Select((tag, i) => (tag, (object)(i % 2 == 0))).ToArray(), default);
        Bytes("0F 00 14 00 0A 02 55 01", slave.LastRequest);
        for (int i = 0; i < 10; i++) Equal(i % 2 == 0, slave.Coils[20 + i]);
        await driver.WriteBatchAsync([(first, 72), (second, 855)], default);
        Bytes("10 00 00 00 02 04 00 48 03 57", slave.LastRequest);
        Equal((ushort)855, slave.Holdings[1]);
        await Fails<DriverRejectedException>(() => driver.WriteBatchAsync([(bits[0], true), (bits[2], false)], default));
        await Fails<DriverRejectedException>(() => driver.WriteBatchAsync([(second, 1), (first, 2)], default));
        Equal(2, slave.WriteCount);
    }

    /// <summary>上层绕过预览直接调用时仍要拒绝禁写、冒名或非法值。</summary>
    private static async Task WriteAsync_InsufficientAuthorityAndInvalidRange_NeverSends()
    {
        using var slave = new ModbusSlave();
        var point = Point("限制", 40, access: "ReadWrite");
        var input = Point("输入", area: "InputRegister");
        var device = Local(slave.Port, point, input);
        var provider = new ModbusProvider();
        await using var denied = provider.Create(device);
        await Fails<DriverRejectedException>(() => denied.WriteAsync(point, 42, default));
        device.AllowWrites = true;
        point.Minimum = 10;
        point.Maximum = 1000;
        await using var driver = provider.Create(device);
        foreach (object value in new object[] { 855.5m, -1, 9, 1001, "非法" })
            await Fails<DriverRejectedException>(() => driver.WriteAsync(point, value, default));
        await Fails<DriverRejectedException>(() => driver.WriteAsync(input, 1, default));
        point.Offset = 41;
        await Fails<DriverRejectedException>(() => driver.WriteAsync(point, 855, default));
        Equal(0, slave.ConnectionCount);
        Equal(0, slave.WriteCount);
    }

    /// <summary>实际执行后丢弃回执，重连读取仅核对旧结果。</summary>
    private static async Task WriteAsync_LostAcknowledgement_DoesNotReplay()
    {
        using var slave = new ModbusSlave();
        var tag = Point("值", access: "ReadWrite");
        var device = Local(slave.Port, tag);
        device.AllowWrites = true;
        device.TimeoutMs = 180;
        await using var driver = new ModbusProvider().Create(device);
        slave.DropNextWriteResponse = true;
        await Fails<TimeoutException>(() => driver.WriteAsync(tag, 855, default));
        Equal((ushort)855, slave.Holdings[0]);
        Equal((ushort)855, (await driver.ReadAsync(default))["值"]);
        Equal(1, slave.WriteCount);
    }

    /// <summary>错回显是未知结果，明确异常则是拒绝，不改用其他功能码。</summary>
    private static async Task WriteAsync_FalseEchoAndExplicitRejection_NoFallback()
    {
        using var slave = new ModbusSlave();
        var tag = Point("值", access: "ReadWrite");
        tag.WriteMode = "Multiple";
        var device = Local(slave.Port, tag);
        device.AllowWrites = true;
        await using var driver = new ModbusProvider().Create(device);
        slave.NextFault = SlaveFault.WrongEcho;
        await Fails<InvalidDataException>(() => driver.WriteAsync(tag, 42, default));
        Bytes("10 00 00 00 01 02 00 2A", slave.LastRequest);
        slave.NextFault = SlaveFault.RejectAddress;
        await Fails<ModbusRejectedException>(() => driver.WriteAsync(tag, 99, default));
        Equal((ushort)42, slave.Holdings[0]);
        Equal(2, slave.WriteCount);
    }

    /// <summary>双罐批号可含中文，连续写入完整 32 字节，短批号不能残留旧值。</summary>
    private static async Task WriteAsync_Utf8BatchNumber_RoundTripsAndClearsTail()
    {
        using var slave = new ModbusSlave();
        var batch = Point("BatchName", 70, type: "String", access: "ReadWrite");
        batch.WordCount = 16;
        var device = Local(slave.Port, batch);
        device.AllowWrites = true;
        await using var driver = new ModbusProvider().Create(device);
        string full = new string('批', 10) + "01";
        await driver.WriteAsync(batch, full, default);
        Equal((ushort)0x3031, slave.Holdings[85]);
        Equal(full, (await driver.ReadAsync(default))[batch.Id]);
        await driver.WriteAsync(batch, "A罐", default);
        Equal((ushort)0x41E7, slave.Holdings[70]);
        Equal((ushort)0, slave.Holdings[85]);
        Equal("A罐", (await driver.ReadAsync(default))[batch.Id]);
        await Fails<DriverRejectedException>(() => driver.WriteAsync(batch, full + "2", default));
        await Fails<DriverRejectedException>(() => driver.WriteAsync(batch, "A\0B", default));
        Equal(2, slave.WriteCount);
        await driver.WriteAsync(batch, "", default);
        Equal("", (await driver.ReadAsync(default))[batch.Id]);
    }

    /// <summary>ASCII 批号不允许问号替代，同时验证字节序和字序翻转。</summary>
    private static async Task WriteAsync_AsciiBatchNumber_RejectsAmbiguousBytes()
    {
        using var slave = new ModbusSlave();
        var tag = Point("批号", type: "String", access: "ReadWrite");
        tag.WordCount = 2;
        tag.Encoding = "ASCII";
        tag.WordOrder = "LowFirst";
        tag.ByteOrder = "LittleEndian";
        var device = Local(slave.Port, tag);
        device.AllowWrites = true;
        await using var driver = new ModbusProvider().Create(device);
        await driver.WriteAsync(tag, "A101", default);
        Bytes("10 00 00 00 02 04 31 30 31 41", slave.LastRequest);
        Equal("A101", (await driver.ReadAsync(default))[tag.Id]);
        await Fails<DriverRejectedException>(() => driver.WriteAsync(tag, "中文", default));
        Equal(1, slave.WriteCount);
        slave.Holdings[1] = 0xffff;
        await Fails<System.Text.DecoderFallbackException>(() => driver.ReadAsync(default));
    }

    /// <summary>同一提供者中多字范围的交叠字不能被另一个逻辑会话写入。</summary>
    private static async Task CreateAsync_CrossDeviceAlias_RejectsOverlappingTarget()
    {
        using var slave = new ModbusSlave();
        var left = Local(slave.Port, Point("值", 40, type: "Float32", access: "ReadWrite"));
        var right = Local(slave.Port, Point("别名", 41, access: "ReadWrite"));
        left.AllowWrites = right.AllowWrites = true;
        var provider = new ModbusProvider();
        await using var one = provider.Create(left);
        Throws<DriverRejectedException>(() => provider.Create(right));
        right.UnitId = 2;
        await using var two = provider.Create(right);
        right.UnitId = 1;
        await one.DisposeAsync();
        await using var replacement = provider.Create(right);
        Equal(true, replacement.OwnsTimeout);
        Equal(0, slave.ConnectionCount);
    }

    /// <summary>通过真实 TCP 连接核对最大读写帧，超限的整次写入不能拆帧。</summary>
    private static async Task WriteBatchAsync_ProtocolLimits_PreservesAllValues()
    {
        using var slave = new ModbusSlave();
        var bits = Enumerable.Range(0, 2000).Select(i => Point($"C{i}", i, "Coil", "Bool", "ReadWrite")).ToArray();
        var words = Enumerable.Range(0, 125).Select(i => Point($"W{i}", i, access: "ReadWrite")).ToArray();
        var device = Local(slave.Port, [.. bits, .. words]);
        device.AllowWrites = true;
        await using var driver = (ModbusDriver)new ModbusProvider().Create(device);
        var coils = bits.Select((t, i) => (t, (object)(i % 2 == 1))).ToArray();
        var registers = words.Select((t, i) => (t, (object)(i * 2))).ToArray();
        await driver.WriteBatchAsync(coils[..1968], default);
        await driver.WriteBatchAsync(registers[..123], default);
        await Fails<DriverRejectedException>(() => driver.WriteBatchAsync(coils[..1969], default));
        await Fails<DriverRejectedException>(() => driver.WriteBatchAsync(registers[..124], default));
        var data = await driver.ReadAsync(default);
        Equal(2, slave.WriteCount);
        Equal(2, slave.ReadCount);
        Equal(2125, data.Count);
        Equal(true, data["C1967"]);
        Equal(false, data["C1968"]);
        Equal((ushort)244, data["W122"]);
        Equal((ushort)0, data["W123"]);
    }
}
