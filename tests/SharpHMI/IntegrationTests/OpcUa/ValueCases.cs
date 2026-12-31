using Mugu.SharpHMI;
using Mugu.SharpHMI.OpcUa;
using Opc.Ua;
using static OpcUaTests.Program;

namespace OpcUaTests;

/// <summary>基于独立固定字节和受控样本的标量验证。</summary>
internal static class ValueCases
{
    /// <summary>核验设计中的 U1、U2、U3、U4 字段片段。</summary>
    public static void Decode_FixedBinaryVectors_MatchesU1ToU4()
    {
        var context = new ServiceMessageContext(DefaultTelemetry.Create(_ => { }));
        using var decoder = new BinaryDecoder(new byte[] {
            1,2,233,3, 3,2,0,5,0,0,0,76,101,118,101,108, 1,5,52,18, 3,0,0,0,230,182,178 }, context);
        Check(decoder.ReadNodeId("U1") == new NodeId(1001u, 2));
        Check(decoder.ReadNodeId("U2") == new NodeId("Level", 2));
        Check(decoder.ReadDataValue("U3").Value is (ushort)0x1234);
        Check(decoder.ReadString("U4") == "液");
    }

    /// <summary>逻辑类型和原生类型必须完全匹配，不能用 Convert 进行隐式符号变换。</summary>
    public static void Encode_AllScalars_PreservesExactRepresentation()
    {
        (string Type, object Value)[] cases =
        [
            ("Bool", false), ("Int16", (short)-2), ("UInt16", (ushort)4660), ("Int32", int.MinValue),
            ("UInt32", uint.MaxValue), ("Int64", long.MinValue), ("UInt64", ulong.MaxValue),
            ("Float32", 1.25f), ("Float64", 3.14159265), ("String", "液")
        ];
        foreach (var item in cases)
        {
            var point = Point(item.Type);
            Check(Equals(point.Decode(point.Encode(item.Value)), item.Value));
            Check(point.Decode(new[] { item.Value }) == null && point.Decode(null) == null);
        }
        Check(Point("UInt16").Decode((short)1) == null && Point("Float64").Decode(double.NaN) == null);
    }

    /// <summary>信任原始状态位。缺时间不虚构，Good 异步受理不能成为设备采纳。</summary>
    public static void Decode_MissingTimeAndOverflow_DoesNotPromote()
    {
        var point = Point("UInt16");
        var value = new DataValue(new Variant((ushort)5));
        var first = UaValues.Decode(point, value, 200);
        Check(first.SourceUtc == null && first.ServerUtc == null && first.ObservedAt == 200);
        value.StatusCode = value.StatusCode.SetOverflow(true);
        Check(UaValues.Decode(point, value, 201).Quality == PointQuality.Uncertain);
        value.StatusCode = StatusCodes.BadNotReadable;
        Check(UaValues.Decode(point, value, 202).Quality == PointQuality.Bad);
        var ack = UaValues.Result(StatusCodes.GoodCompletesAsynchronously);
        Check(ack.State == DriverWriteState.Acknowledged && ack.Detail.Contains("异步"));
        Check(UaValues.Result(StatusCodes.BadNotWritable).State == DriverWriteState.Rejected);
        Check(UaChanges.Next(uint.MaxValue) == 1);
    }

    /// <summary>只按 URI 查询索引，多个合法标识形式不可互换。</summary>
    public static void Resolve_DifferentIdKinds_UsesNamespaceUri()
    {
        var spaces = new NamespaceTable();
        spaces.GetIndexOrAppend("urn:placeholder");
        var index = spaces.GetIndexOrAppend("urn:plant");
        var guid = Guid.NewGuid();
        Check(Point("UInt16", "s=1001").Resolve(spaces) == new NodeId("1001", index));
        Check(Point("UInt16", "i=1001").Resolve(spaces) == new NodeId(1001u, index));
        Check(Point("UInt16", "g=" + guid).Resolve(spaces) == new NodeId(guid, index));
        Check(Point("UInt16", "b=AQID").Resolve(spaces) == new NodeId(new byte[] { 1, 2, 3 }, index));
    }

    /// <summary>样本类型按计划直接构造，不依赖服务器响应。</summary>
    private static UaPoint Point(string type, string address = "s=Level") =>
        new(new Tag { Type = type, Address = address, Options = { new() { Key = "NamespaceUri", Value = "urn:plant" } } });
}
