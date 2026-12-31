namespace Mugu.SharpHMI.TestPlugin;

/// <summary>独立协议替身，没有 Modbus 地址含义。</summary>
public sealed class OtherProvider : IDriverProvider
{
    /// <summary>只匹配独立标识。</summary>
    public bool Supports(string driver) => driver == "Other";
    /// <summary>构造只读固定样本。</summary>
    public IPointDriver Create(Device device) => new OtherDriver();

    /// <summary>用于检验核心无传输依赖。</summary>
    private sealed class OtherDriver : IPointDriver
    {
        /// <summary>稳定返回已知液位。</summary>
        public Task<IReadOnlyDictionary<string, object>> ReadAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string, object>>(new Dictionary<string, object> { ["Level"] = 72 });
        /// <summary>不允许写。</summary>
        public Task WriteAsync(Tag tag, object value, CancellationToken token) => throw new DriverRejectedException("只读");
        /// <summary>没有外部句柄。</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>自定义算法验证跨程序集发现。</summary>
public sealed class Twice : IPointFunction
{
    public string Id => "Double";
    public int Arity => 1;
    /// <summary>工程值翻倍。</summary>
    public object Evaluate(IReadOnlyList<object> arguments) => Convert.ToDecimal(arguments[0]) * 2;
}
