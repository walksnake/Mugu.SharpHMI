using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Mugu.SharpHMI;
using Mugu.SharpHMI.TwinCatAds;
using TwinCAT.Ads;
using TwinCAT.Ads.Server;
using TwinCAT.Ads.Server.TypeSystem;
using TwinCAT.Ads.TcpRouter;
using TwinCAT.Ads.TypeSystem;
using TwinCAT.TypeSystem;

namespace CrossCheck;

internal static partial class Program
{
    /// <summary>禁止外部路由和 TLS 监听，临时端口只用于本机 SDK 回环通道。</summary>
    private static async Task AdsAsync(int port, CancellationToken token)
    {
        var router = new AmsTcpIpRouter(new AmsNetId("1.2.3.4.1.1"), 48898, IPAddress.Loopback,
            port, [IPAddress.Loopback], 0, NullLoggerFactory.Instance) { AllowUnsecureAds = false };
        if (router.ServerTls != null) throw new InvalidOperationException("不允许启动外部监听");
        var routing = router.StartAsync(token);
        try
        {
            using var server = new Plant(port);
            await server.ConnectServerAsync(token);
            await ExerciseAsync(server, port, token);
        }
        finally
        {
            router.Stop();
            await routing;
        }
    }

    /// <summary>要求符号元数据、句柄、批读、写回和变更通知都走官方 SDK。</summary>
    private static async Task ExerciseAsync(Plant server, int port, CancellationToken token)
    {
        var device = Station("TwinCatAds", null, ("NetId", "1.2.3.4.1.1"), ("AmsPort", "851"),
            ("LoopbackRouterPort", port.ToString()), ("Acquisition", "Notify"));
        device.Tags.AddRange([Point("Level", "GVL.Level"), Point("Limit", "GVL.Limit", writable: true)]);
        device.Tags.Add(Point("Missing", "GVL.Absent"));
        await using var driver = (IDetailedPointDriver)new TwinCatAdsProvider().Create(device);
        var baseline = await driver.AcquireAsync(ReadIntent.Baseline, null, token);
        Equal(baseline, "Level", (ushort)0x1234);
        Equal(baseline, "Limit", (ushort)800);
        Rejected(baseline, "Missing", "ADS 0x00000710");
        await WriteAsync(driver, device.Tags[1], (ushort)855, token);
        server.CheckAndUpdate();
        await WaitForChangeAsync(driver, token);
        server.ExportEvidence();
    }
}

/// <summary>仅为 Beckhoff 服务端声明两个变量和内存，不构造任何 ADS 请求、回复或通知报文。</summary>
internal sealed class Plant(int port) : AdsSymbolicServer(851, "Plant", LocalConfig(port), NullLoggerFactory.Instance)
{
    private readonly ConcurrentDictionary<string, ushort> _values = new()
    {
        ["GVL.Level"] = 0x1234, ["GVL.Limit"] = 800
    };

    /// <summary>避免修改系统路由配置。</summary>
    private static IConfiguration LocalConfig(int port) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AmsRouter:LoopbackIP"] = "127.0.0.1",
            ["AmsRouter:LoopbackPort"] = port.ToString(),
            ["AmsRouter:ChannelPortType"] = "Loopback", ["AmsRouter:ChannelProtocol"] = "Ads"
        }).Build();

    /// <summary>由 SDK 分配地址和符号句柄。</summary>
    protected override void OnCreateSymbols()
    {
        var area = new DataArea("Data", 0x4020, 0, 128);
        var type = new PrimitiveType("UINT", typeof(ushort));
        ArgumentNullException.ThrowIfNull(symbolFactory);
        symbolFactory.AddDataArea(area).AddType(type)
            .AddSymbol("GVL.Level", type, area).AddSymbol("GVL.Limit", type, area);
    }

    /// <summary>测试站只在运行态开放写入。</summary>
    protected override Task<ResultReadDeviceState> OnReadDeviceStateAsync(AmsAddress sender, uint id,
        CancellationToken token) => Task.FromResult(ResultReadDeviceState.CreateSuccess(new StateInfo(AdsState.Run, 0)));

    /// <summary>暴露本机 UINT 存储，所有传输由 SDK 接管。</summary>
    protected override AdsErrorCode OnReadRawValue(ISymbol symbol, Span<byte> buffer) =>
        BitConverter.TryWriteBytes(buffer, _values[symbol.InstancePath]) ? AdsErrorCode.NoError : AdsErrorCode.DeviceInvalidSize;

    /// <summary>写入由官方符号对象指向的变量。</summary>
    protected override AdsErrorCode OnWriteRawValue(ISymbol symbol, ReadOnlySpan<byte> buffer) =>
        OnSetValue(symbol, BitConverter.ToUInt16(buffer), out _);

    /// <summary>SDK 依据变化标记决定是否应通知调用者。</summary>
    protected override AdsErrorCode OnSetValue(ISymbol symbol, object value, out bool changed)
    {
        changed = _values[symbol.InstancePath] != (ushort)value;
        _values[symbol.InstancePath] = (ushort)value;
        return AdsErrorCode.NoError;
    }

    /// <summary>保留 UINT 类型，使 SDK 能独立检查值的大小。</summary>
    protected override AdsErrorCode OnGetValue(ISymbol symbol, out object? value)
    {
        value = _values[symbol.InstancePath];
        return AdsErrorCode.NoError;
    }

    /// <summary>直接核对内存，再从服务端改变另一个点。</summary>
    internal void CheckAndUpdate()
    {
        if (_values["GVL.Limit"] != 855 || _values["GVL.Level"] != 0x1234)
            throw new InvalidDataException("ADS 写入值或地址不符");
        if (SetValue("GVL.Level", (ushort)0x5678) != AdsErrorCode.NoError)
            throw new InvalidDataException("ADS 服务端赋值失败");
    }

    /// <summary>命令行向编排器交付实际内存快照，供 JSON 报告使用。</summary>
    internal void ExportEvidence() => Console.Out.Write(System.Text.Json.JsonSerializer.Serialize(_values));
}
