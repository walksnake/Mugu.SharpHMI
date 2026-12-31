namespace Mugu.SharpHMI;

/// <summary>统一设备标识和传输参数，具体能力由驱动在创建会话时校验。</summary>
public class Device
{
    internal HashSet<string> Declared { get; } = [];

    /// <summary>在序列化回填默认值之前拒绝端点冲突与跨协议字段。</summary>
    public void ValidateNative(bool usesHostPort)
    {
        string[] expected = usesHostPort ? [nameof(Host), nameof(Port)] : [];
        if (usesHostPort && (string.IsNullOrWhiteSpace(Host) || Port is < 1 or > 65535))
            throw new ArgumentException($"{Id} 的 Host 或 Port 无效");
        if (!Declared.SetEquals(expected))
            throw new ArgumentException($"{Id} 需要显式声明 [{string.Join(",", expected)}]，实际 [{string.Join(",", Declared)}]");
        foreach (var tag in Tags)
        {
            if (tag.Declared.Any(k => k != nameof(Tag.WordCount) || tag.Type != "String") ||
                string.IsNullOrWhiteSpace(tag.Address))
                throw new ArgumentException($"{Id}.{tag.Id} 需要原生 Address，不能声明 [{string.Join(",", tag.Declared)}]");
            if (tag.Access != "WriteOnly" && PollIntervalMs >= tag.MaxAgeMs)
                throw new ArgumentException($"{Id}.{tag.Id} 点位有效期必须大于采集周期");
        }
    }

    public List<DriverOption> Options { get; } = [];
    public string Id { get; set; } = "";
    public string Driver { get; set; } = "ModbusTcp";
    public string Host { get; set { Declared.Add(nameof(Host)); field = value; } } = "127.0.0.1";
    public int Port { get; set { Declared.Add(nameof(Port)); field = value; } } = 502;
    public byte UnitId { get; set { Declared.Add(nameof(UnitId)); field = value; } } = 1;
    public int TimeoutMs { get; set; } = 1500;
    public int PollIntervalMs { get; set; } = 250;
    public bool AllowWrites { get; set; }
    public string ByteOrder { get; set { Declared.Add(nameof(ByteOrder)); field = value; } } = "BigEndian";
    public string WordOrder { get; set { Declared.Add(nameof(WordOrder)); field = value; } } = "HighFirst";
    public string AllowedFunctions { get; set { Declared.Add(nameof(AllowedFunctions)); field = value; } } = "1,2,3,4,5,6,15,16";
    public int MaxReadRegisters { get; set { Declared.Add(nameof(MaxReadRegisters)); field = value; } } = 125;
    public int MaxWriteRegisters { get; set { Declared.Add(nameof(MaxWriteRegisters)); field = value; } } = 123;
    public int MaxReadBits { get; set { Declared.Add(nameof(MaxReadBits)); field = value; } } = 2000;
    public int MaxWriteBits { get; set { Declared.Add(nameof(MaxWriteBits)); field = value; } } = 1968;
    public string PortName { get; set { Declared.Add(nameof(PortName)); field = value; } } = "COM1";
    public int BaudRate { get; set { Declared.Add(nameof(BaudRate)); field = value; } } = 9600;
    public string Parity { get; set { Declared.Add(nameof(Parity)); field = value; } } = "Even";
    public int DataBits { get; set { Declared.Add(nameof(DataBits)); field = value; } } = 8;
    public int StopBits { get; set { Declared.Add(nameof(StopBits)); field = value; } } = 1;
    public List<Tag> Tags { get; } = [];
}

/// <summary>点位默认只读，按点可覆盖设备字节序和字序。</summary>
public class Tag
{
    internal HashSet<string> Declared { get; } = [];
    public List<DriverOption> Options { get; } = [];
    public string Id { get; set; } = "";
    public string Area { get; set { Declared.Add(nameof(Area)); field = value; } } = "HoldingRegister";
    public int Offset { get; set { Declared.Add(nameof(Offset)); field = value; } }
    public string Type { get; set; } = "UInt16";
    public string Access { get; set; } = "ReadOnly";
    public string WriteMode { get; set { Declared.Add(nameof(WriteMode)); field = value; } } = "Auto";
    public string? ByteOrder { get; set { Declared.Add(nameof(ByteOrder)); field = value; } }
    public string? WordOrder { get; set { Declared.Add(nameof(WordOrder)); field = value; } }
    public int? Bit { get; set { Declared.Add(nameof(Bit)); field = value; } }
    public decimal? Minimum { get; set; }
    public decimal? Maximum { get; set; }
    public int MaxAgeMs { get; set; } = 3000;
    public string Initial { get; set; } = "0";
    public string Address { get; set; } = "";
    public int WordCount { get; set { Declared.Add(nameof(WordCount)); field = value; } }
    public string Encoding { get; set; } = "UTF-8";
}

/// <summary>按驱动标识匹配，在应用层组合设备实例。</summary>
public interface IDriverProvider
{
    /// <summary>原生协议显式声明端点来源，旧驱动沿用原有配置约定。</summary>
    bool? UsesHostPort => null;
    /// <summary>声明支持的传输，不访问设备。</summary>
    bool Supports(string driver);
    /// <summary>验证点表，按会话隔离连接。</summary>
    IPointDriver Create(Device device);
}

/// <summary>驱动负责批读和单次写入，不重放失败写操作。</summary>
public interface IPointDriver : IAsyncDisposable
{
    /// <summary>共享物理通道由驱动取得通道后再计时，避免本站承担邻站的超时。</summary>
    bool OwnsTimeout => false;
    /// <summary>返回本站点位短名到最新工程原值的映射。</summary>
    Task<IReadOnlyDictionary<string, object>> ReadAsync(CancellationToken token);
    /// <summary>只有收到匹配回执才能正常返回。</summary>
    Task WriteAsync(Tag tag, object value, CancellationToken token);
}

/// <summary>协议或发送前校验明确拒绝，与发送后的未知结果分开。</summary>
public class DriverRejectedException(string message) : Exception(message);
