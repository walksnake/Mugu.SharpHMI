using System.Text;
using Mugu.SharpHMI;
using Mugu.SharpHMI.TwinCatAds;

internal static partial class Program
{
    /// <summary>坏配置在启动前拒绝，不得建立路由或默认选用其他 PLC。</summary>
    private static void Configure_ConflictingSymbolsAndOptions_Rejects()
    {
        var options = new Device
        {
            Driver = "TwinCatAds", Tags = { new() { Id = "A", Address = "GVL.Limit", Access = "ReadWrite" } }
        };
        Reject<ArgumentException>(() => Create(options));
        options.Options.Add(new() { Key = "NetId", Value = "1.2.3.4.5.256" });
        Reject<ArgumentException>(() => Create(options));
        options.Options[0].Value = "1.2.3.4.1.1";
        options.Options.Add(new() { Key = "AmsPort", Value = "48898" });
        Reject<ArgumentException>(() => Create(options));
        options.Options[1].Value = "851";
        options.Tags.Add(new() { Id = "B", Address = "gvl.limit", Access = "ReadWrite" });
        Reject<ArgumentException>(() => Create(options));
        options.Tags.RemoveAt(1);
        options.Tags[0].Bit = 3;
        Reject<ArgumentException>(() => Create(options));
        options.Tags[0].Bit = null;
        options.Options.Add(new() { Key = "NetId", Value = "1.2.3.4.1.1" });
        Reject<ArgumentException>(() => Create(options));
        options.Options[2].Key = "Typo";
        Reject<ArgumentException>(() => Create(options));
    }

    /// <summary>固定向量独立于模拟器和产品实现，核对大小端、有符号性及浮点布局。</summary>
    private static void Encode_TypedScalarsAndStrings_HasExactRepresentation()
    {
        (string Type, object Value, string Hex)[] vectors =
        [
            ("Bool", true, "01"), ("UInt16", (ushort)0x1234, "3412"), ("Int16", (short)-2, "FEFF"),
            ("Int32", -2, "FEFFFFFF"), ("UInt32", 0x11223344u, "44332211"),
            ("Int64", -3L, "FDFFFFFFFFFFFFFF"), ("UInt64", 0x1122334455667788UL, "8877665544332211"),
            ("Float32", 1f, "0000803F"), ("Float64", -1d, "000000000000F0BF")
        ];
        foreach (var (type, value, hex) in vectors)
        {
            var field = Field(type);
            Check(Equals(AdsValues.Decode(field, Convert.FromHexString(hex)), value));
            Check(Convert.ToHexString(AdsValues.Encode(field, value)) == hex);
        }
        Reject<InvalidDataException>(() => AdsValues.Decode(Field("Bool"), [2]));
        Reject<InvalidDataException>(() => AdsValues.Decode(Field("Float32"), [0, 0, 128, 127]));
        Reject<ArgumentException>(() => Field("String"));
        var text = AdsField.From(Text("STRING", 4));
        Reject<InvalidDataException>(() => AdsValues.Decode(text, [1, 2, 3, 4, 5]));
        Reject<DecoderFallbackException>(() => AdsValues.Decode(text, [0xFF, 0, 0, 0, 0]));
        var writable = Text("STRING", 4);
        writable.Access = "ReadWrite";
        Reject<ArgumentException>(() => AdsField.From(writable));
    }

    /// <summary>冻结单项配置用于纯转换校验。</summary>
    private static AdsField Field(string type) =>
        AdsField.From(new() { Id = "Value", Address = "GVL.Value", Type = type });

    /// <summary>字符容量包含在点表的原生协议选项中。</summary>
    private static Tag Text(string kind, int size) => new()
    {
        Id = kind, Address = "GVL." + kind, Type = "String", Options =
        {
            new() { Key = "PlcType", Value = kind },
            new() { Key = "Capacity", Value = size.ToString(System.Globalization.CultureInfo.InvariantCulture) }
        }
    };

    /// <summary>通知句柄过期、时间逆序和积压必须可区分。</summary>
    private static void Drain_StaleAndOverflowingNotifications_FaultsOnlyCurrentSession()
    {
        var inbox = new AdsInbox(2);
        var now = DateTimeOffset.UtcNow;
        var symbols = new Dictionary<string, BoundField> { ["Value"] = new(Field("Int16"), 1, 7) };
        inbox.Offer(6, "Value", now);
        Check(inbox.Take(symbols).Ids.Count == 0);
        inbox.Offer(7, "Value", now);
        Check(!inbox.Take(symbols).Gap);
        inbox.Offer(7, "Value", now.AddSeconds(-1));
        Check(inbox.Take(symbols).Gap);
        for (int i = 0; i < 3; i++) inbox.Offer(7, "Value", now);
        Check(inbox.Take(symbols).Gap);
        Check(!new AdsInbox(2).Take(symbols).Gap);
    }

    /// <summary>要求拒绝类型准确，避免测试捕获自身断言异常。</summary>
    private static void Reject<T>(Action check) where T : Exception
    {
        try { check(); }
        catch (T) { return; }
        throw new InvalidOperationException("未发生预期拒绝 " + typeof(T).Name);
    }
}
