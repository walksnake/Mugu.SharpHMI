using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TwinCAT.Ads;

namespace Mugu.SharpHMI.TwinCatAds;

/// <summary>用独立结果类型隔离上层与 SDK 的内存和错误类型。</summary>
internal readonly record struct AdsReply(uint Code, int Count)
{
    public string Status => $"ADS 0x{Code:X8}";
    public bool InvalidHandle => Code is 0x703 or 0x710 or 0x711 or 0x714;
    // 0740H 起为客户端错误，0756H 等传输取消决不能误报成设备明确拒绝。
    public bool DeviceError => Code is >= 0x700 and <= 0x73C && Code != 0x719;
    public bool Refused => Code is >= 0x701 and <= 0x718 or 0x721 or 0x722 or 0x723 or 0x734 or 0x735;

    /// <summary>读写服务收到非设备级错误时不能继续使用旧连接。</summary>
    public void Require(int? length = null)
    {
        if (Code != 0) throw new IOException(Status);
        if (length != null && length != Count) throw new InvalidDataException($"ADS 长度 {Count}，预期 {length}。");
    }
}

/// <summary>只暴露当前驱动所需的符号服务，禁止页面接触 SDK 客户端和路由。</summary>
internal interface IAdsAccess : IDisposable
{
    bool Invalidated { get; }
    event Action<uint, string, DateTimeOffset>? Changed;
    Task ConnectAsync(CancellationToken token);
    Task<string> StateAsync(CancellationToken token);
    Task<AdsReply> ReadAsync(uint group, uint offset, Memory<byte> buffer, CancellationToken token);
    Task<AdsReply> ExchangeAsync(uint group, uint offset, Memory<byte> target,
        ReadOnlyMemory<byte> source, CancellationToken token);
    Task<AdsReply> WriteAsync(uint group, uint offset, ReadOnlyMemory<byte> data, CancellationToken token);
    Task<(uint Handle, AdsReply Reply)> SubscribeAsync(AdsField field, uint handle, CancellationToken token);
    Task RemoveAsync(uint handle, CancellationToken token);
}

/// <summary>仅通过官方 AdsClient 发出请求，依赖已配置 Router。测试时单独注入回环路由地址。</summary>
internal sealed class AdsAccess : IAdsAccess
{
    private readonly AdsClient _client;
    private readonly AdsOptions _options;
    private volatile bool _invalidated;
    public bool Invalidated => _invalidated;
    public event Action<uint, string, DateTimeOffset>? Changed;

    /// <summary>应用级配置只影响本客户端实例，不改注册表、路由表或环境变量。</summary>
    public AdsAccess(AdsOptions options, ILoggerFactory logging)
    {
        _options = options;
        _client = options.RouterPort == 0 ? new AdsClient(logging) :
            new AdsClient(TestRouter(options.RouterPort), logging);
        _client.Timeout = options.Timeout;
        _client.AdsNotification += OnNotification;
        _client.AdsNotificationsInvalidated += (_, _) => _invalidated = true;
        _client.AdsNotificationError += (_, _) => _invalidated = true;
        _client.RouterStateChanged += (_, _) => _invalidated = true;
    }

    /// <summary>独立回环模拟帧端只绑定 127.0.0.1，绝不接受远端主机。</summary>
    private static IConfiguration TestRouter(int port) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AmsRouter:LoopbackIP"] = "127.0.0.1",
            ["AmsRouter:LoopbackPort"] = port.ToString(CultureInfo.InvariantCulture),
            ["AmsRouter:ChannelPortType"] = "Loopback", ["AmsRouter:ChannelProtocol"] = "Ads"
        }).Build();

    /// <summary>连接的是目标的 AMS 端口，而非 ADS/TCP 监听端口。</summary>
    public Task ConnectAsync(CancellationToken token) =>
        _client.ConnectAsync(new AmsNetId(_options.NetId), _options.AmsPort, token);

    /// <summary>通过运行状态判断目标实际可达，Router 注册成功本身不构成在线证据。</summary>
    public async Task<string> StateAsync(CancellationToken token)
    {
        var result = await _client.ReadStateAsync(token).ConfigureAwait(false);
        new AdsReply((uint)result.ErrorCode, 0).Require();
        return result.State.AdsState.ToString();
    }

    /// <summary>只保留通知身份和时间，绝不把 SDK 托管的短生命周期内存交给其他线程。</summary>
    private void OnNotification(object? sender, AdsNotificationEventArgs args)
    {
        if (args.UserData is string id) Changed?.Invoke(args.Handle, id, args.TimeStamp);
    }

    /// <summary>按实际返回的字节数解码。</summary>
    public async Task<AdsReply> ReadAsync(uint group, uint offset, Memory<byte> buffer, CancellationToken token)
    {
        var result = await _client.ReadAsync(group, offset, buffer.Length, token).ConfigureAwait(false);
        if (result.Succeeded) result.Data.CopyTo(buffer);
        return new((uint)result.ErrorCode, result.Data.Length);
    }

    /// <summary>元数据、句柄和批读均通过同一 ReadWrite 服务。</summary>
    public async Task<AdsReply> ExchangeAsync(uint group, uint offset, Memory<byte> target,
        ReadOnlyMemory<byte> source, CancellationToken token)
    {
        var result = await _client.ReadWriteAsync(group, offset, target.Length, source, token).ConfigureAwait(false);
        if (result.Succeeded) result.Data.CopyTo(target);
        return new((uint)result.ErrorCode, result.Data.Length);
    }

    /// <summary>保留写应答原始码，不重试。</summary>
    public async Task<AdsReply> WriteAsync(uint group, uint offset, ReadOnlyMemory<byte> data, CancellationToken token)
    {
        var result = await _client.WriteAsync(group, offset, data, token).ConfigureAwait(false);
        return new((uint)result.ErrorCode, 0);
    }

    /// <summary>按已验证的值句柄订阅，通知句柄必须单独注销。</summary>
    public async Task<(uint Handle, AdsReply Reply)> SubscribeAsync(AdsField field, uint handle, CancellationToken token)
    {
        var mode = new NotificationSettings(AdsTransMode.OnChange, _options.Cycle, 0);
        var result = await _client.AddDeviceNotificationAsync(0xF005, handle, field.Size, mode, field.Id, token)
            .ConfigureAwait(false);
        return (result.Handle, new((uint)result.ErrorCode, 0));
    }

    /// <summary>先释放通知再释放变量。</summary>
    public async Task RemoveAsync(uint handle, CancellationToken token)
    {
        var result = await _client.DeleteDeviceNotificationAsync(handle, token).ConfigureAwait(false);
        new AdsReply((uint)result.ErrorCode, 0).Require();
    }

    /// <summary>旧客户的延迟通知无法再进入会话队列。</summary>
    public void Dispose()
    {
        _client.AdsNotification -= OnNotification;
        _client.Dispose();
    }
}
