namespace Mugu.SharpHMI.ModbusTests;

/// <summary>按设计稿向量、地址边界和手工字节布局校验协议，不依赖网络。</summary>
internal static class AddressTests
{
    /// <summary>只执行寻址与数值相关测试。</summary>
    public static Task VerifyAsync()
    {
        BuildPdu_DesignVectors_MatchesWireBytes();
        BuildPdu_QuantityLimits_RejectsOverflow();
        Plan_SparsePoints_AvoidsHoles();
        Create_InvalidPoint_RejectsConfiguration();
        Create_WriteCapabilityConflict_FailsBeforeConnect();
        Decode_FourLayouts_RoundTripsKnownFloat();
        Decode_ExtremeValues_PreservesTypes();
        Plan_CustomCodec_ResolvesOnlyOne();
        Create_StringLimits_RejectsInvalidMapping();
        return Task.CompletedTask;
    }

    /// <summary>八个预期请求来自评审记录，不能调用同一编码器生成预期值。</summary>
    private static void BuildPdu_DesignVectors_MatchesWireBytes()
    {
        Bytes("01 00 0A 00 02", ModbusPdu.Read(1, 10, 2));
        Bytes("02 00 15 00 01", ModbusPdu.Read(2, 21, 1));
        Bytes("03 00 64 00 02", ModbusPdu.Read(3, 100, 2));
        Bytes("04 00 00 00 01", ModbusPdu.Read(4, 0, 1));
        Bytes("05 00 14 FF 00", ModbusPdu.Write(5, 20, 1, [1]));
        Bytes("06 00 28 03 57", ModbusPdu.Write(6, 40, 1, [3, 0x57]));
        Bytes("0F 00 14 00 01 01 01", ModbusPdu.Write(15, 20, 1, [1]));
        Bytes("10 00 28 00 02 04 00 00 42 AB", ModbusPdu.Write(16, 40, 2, [0, 0, 0x42, 0xab]));
    }

    /// <summary>最大帧和恰好超过一单位的输入分别验证。</summary>
    private static void BuildPdu_QuantityLimits_RejectsOverflow()
    {
        Bytes("01 00 00 07 D0", ModbusPdu.Read(1, 0, 2000));
        Bytes("03 00 00 00 7D", ModbusPdu.Read(3, 0, 125));
        Bytes("03 FF FF 00 01", ModbusPdu.Read(3, 65535, 1));
        Bytes("04 FF FE 00 02", ModbusPdu.Read(4, 65534, 2));
        Equal(252, ModbusPdu.Write(15, 0, 1968, new byte[246]).Length);
        Equal(252, ModbusPdu.Write(16, 0, 123, new byte[246]).Length);
        Throws<DriverRejectedException>(() => ModbusPdu.Read(1, 0, 2001));
        Throws<DriverRejectedException>(() => ModbusPdu.Read(3, 0, 126));
        Throws<DriverRejectedException>(() => ModbusPdu.Read(4, 65535, 2));
        Throws<DriverRejectedException>(() => ModbusPdu.Write(15, 0, 1969, new byte[247]));
        Throws<DriverRejectedException>(() => ModbusPdu.Write(16, 0, 124, new byte[248]));
        Throws<DriverRejectedException>(() => ModbusPdu.Write(5, 0, 1, [0xff]));
        Throws<DriverRejectedException>(() => ModbusPdu.Read(3, int.MaxValue, 1));
        Throws<DriverRejectedException>(() => ModbusPdu.Read(3, 0, 0));
        Throws<DriverRejectedException>(() => ModbusPdu.Read(8, 0, 2));
    }

    /// <summary>相同地址只读一次，协议限制和设备限制取较小者。</summary>
    private static void Plan_SparsePoints_AvoidsHoles()
    {
        var device = Local(502, Point("A"), Point("镜像"), Point("B", 1), Point("C", 2), Point("D", 5),
            Point("E", 6, type: "Float32"), Point("F", 8, access: "WriteOnly"));
        device.MaxReadRegisters = 2;
        var planner = new ModbusPlanner(device, [new ModbusValueCodec()]);
        Equal(4, planner.Reads.Count);
        Equal(3, planner.Reads[0].Members.Length);
        Bytes("03 00 00 00 02", planner.Reads[0].Request);
        Bytes("03 00 02 00 01", planner.Reads[1].Request);
        Bytes("03 00 05 00 01", planner.Reads[2].Request);
        Bytes("03 00 06 00 02", planner.Reads[3].Request);
    }

    /// <summary>每个非法组合必须在启动阶段被拒绝，不能等待控制器返回错误。</summary>
    private static void Create_InvalidPoint_RejectsConfiguration()
    {
        var provider = new ModbusProvider();
        foreach (var tag in new[] { Point("X", -1), Point("X", 65535, type: "Float32"),
            Point("X", area: "Coil"), Point("X", type: "Bool"),
            Point("X", area: "InputRegister", access: "ReadWrite"), Point("X", type: "Unknown"),
            new Tag { Id = "X", Type = "Bool", Bit = 16 }, new Tag { Id = "X", WordOrder = "DCAB" },
            new Tag { Id = "X", Bit = 1, Type = "Bool", Access = "WriteOnly" } })
            Throws<DriverRejectedException>(() => provider.Create(Local(502, tag)));
        var tiny = Local(502, Point("D", 65534, type: "UInt32"));
        tiny.MaxReadRegisters = 1;
        Throws<DriverRejectedException>(() => provider.Create(tiny));
    }

    /// <summary>有歧义的别名、分裂写入或缺少功能码都应被阻止。</summary>
    private static void Create_WriteCapabilityConflict_FailsBeforeConnect()
    {
        var point = Point("A", type: "Int32", access: "ReadWrite");
        var device = Local(502, point, Point("B", 1, access: "WriteOnly"));
        var provider = new ModbusProvider();
        Throws<DriverRejectedException>(() => provider.Create(device));
        device.Tags.RemoveAt(1);
        device.AllowedFunctions = "3,6";
        Throws<DriverRejectedException>(() => provider.Create(device));
        device.AllowedFunctions = "3,16";
        point.WriteMode = "Single";
        Throws<DriverRejectedException>(() => provider.Create(device));
        point.WriteMode = "Auto";
        device.MaxWriteRegisters = 1;
        Throws<DriverRejectedException>(() => provider.Create(device));
    }

    /// <summary>四种寄存器排列都应读回相同的 85.5，点属性优先于设备默认值。</summary>
    private static void Decode_FourLayouts_RoundTripsKnownFloat()
    {
        var device = new Device { ByteOrder = "LittleEndian", WordOrder = "LowFirst" };
        foreach (var (bytes, words, wire) in new[] { ("BigEndian", "HighFirst", "42AB0000"),
             ("BigEndian", "LowFirst", "000042AB"), ("LittleEndian", "HighFirst", "AB420000"),
             ("LittleEndian", "LowFirst", "0000AB42") })
        {
            var tag = Point("温度", type: "Float32");
            tag.ByteOrder = bytes;
            tag.WordOrder = words;
            var member = new ModbusPoint(device, tag, [new ModbusValueCodec()]);
            var buffer = new byte[4];
            member.Encode(0, 85.5m, buffer);
            Bytes(wire, buffer);
            Equal(85.5f, member.Decode(0, Convert.FromHexString(wire)));
        }
    }

    /// <summary>极值和浮点数互转不能丢位。</summary>
    private static void Decode_ExtremeValues_PreservesTypes()
    {
        var codec = new ModbusValueCodec();
        foreach (var (type, value) in new Dictionary<string, object>
        {
            ["Int16"] = short.MinValue, ["UInt16"] = ushort.MaxValue, ["UInt32"] = uint.MaxValue,
            ["Int32"] = int.MinValue, ["Int64"] = long.MinValue, ["UInt64"] = ulong.MaxValue,
            ["Float32"] = float.Epsilon, ["Float64"] = double.MaxValue
        })
        {
            byte[] data = new byte[2 * codec.Words(type)];
            codec.Encode(type, value, data);
            Equal(value, codec.Decode(type, data));
        }
        Throws<DriverRejectedException>(() => codec.Encode("Float32", double.MaxValue, new byte[4]));
        Throws<DriverRejectedException>(() => codec.Encode("Float64", double.NaN, new byte[8]));
    }

    /// <summary>自定义值类型可挂接，冲突时启动失败。</summary>
    private static void Plan_CustomCodec_ResolvesOnlyOne()
    {
        var digit = new DigitCodec();
        var tag = Point("D", type: "Digit");
        var point = new ModbusPoint(new Device(), tag, [digit]);
        Equal(7, point.Decode(0, [0, 7]));
        var provider = new ModbusProvider([digit, digit]);
        Throws<DriverRejectedException>(() => provider.Create(Local(502, tag)));
    }

    /// <summary>字符串宽度固定，写入过长、未知编码和点位越界都应在启动时阻止。</summary>
    private static void Create_StringLimits_RejectsInvalidMapping()
    {
        var provider = new ModbusProvider();
        var tag = Point("批号", 65535, type: "String", access: "ReadWrite");
        var device = Local(502, tag);
        Throws<DriverRejectedException>(() => provider.Create(device));
        tag.WordCount = 2;
        Throws<DriverRejectedException>(() => provider.Create(device));
        tag.Offset = 70;
        tag.WordCount = 124;
        Throws<DriverRejectedException>(() => provider.Create(device));
        tag.WordCount = 16;
        tag.Encoding = "未注册编码";
        Throws<DriverRejectedException>(() => provider.Create(device));
    }

    /// <summary>单字低四位模拟一个扩展类型。</summary>
    private sealed class DigitCodec : IModbusValueCodec
    {
        /// <summary>独立登记类型名。</summary>
        public int Words(string type) => type == "Digit" ? 1 : 0;
        /// <summary>读取低四位。</summary>
        public object Decode(string type, ReadOnlySpan<byte> bytes) => bytes[1] & 15;
        /// <summary>只为测试替身定义写入口。</summary>
        public void Encode(string type, object value, Span<byte> bytes) => bytes[1] = (byte)((int)value & 15);
    }
}
