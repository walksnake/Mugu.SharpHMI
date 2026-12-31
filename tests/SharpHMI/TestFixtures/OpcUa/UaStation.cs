using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Opc.Ua;

namespace Mugu.SharpHMI.TestFixtures.OpcUa;

/// <summary>独立的 UA TCP 回环站。示例不依赖 UA 服务进程或系统证书存储。</summary>
public sealed class UaStation : IAsyncDisposable
{
    internal const string PlantUri = "urn:sharphmi:fixture:plant";
    private readonly StationSecurity _security = new();
    private readonly ITelemetryContext _telemetry = DefaultTelemetry.Create(_ => { });
    private readonly int _port = ReservePort();
    private StationServer? _server;
    private int _previousWrites;
    private PlantNodes Nodes => _server?.Nodes ?? throw new InvalidOperationException("模拟站未启动");

    public string EndpointUrl => $"opc.tcp://127.0.0.1:{_port}/Plant";
    public string Reference => _security.Reference;
    public ushort NamespaceIndex => Nodes.Index;
    public ushort Level { get => (ushort)Nodes.Value("Level"); set => Nodes.Update("Level", value); }
    public ushort Limit { get => (ushort)Nodes.Value("Limit"); set => Nodes.Update("Limit", value); }
    public int WriteCount => _previousWrites + (_server?.Nodes.Writes ?? 0);

    /// <summary>只允许通过工厂创建完成启动和校验的夹具。</summary>
    private UaStation() { }

    /// <summary>在系统可用的动态端口启动，释放时一并移除临时密钥。</summary>
    public static async Task<UaStation> StartAsync()
    {
        var fixture = new UaStation();
        try
        {
            await Task.Run(() => fixture.StartServerAsync(0)).ConfigureAwait(false);
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>绑定明确的回环 IP，避免 DNS 主机名被解释成所有网卡。</summary>
    private static int ReservePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    /// <summary>仅修改连接参数和标签所属的命名空间，不改变调用者的写权限。</summary>
    public void Configure(Device device)
    {
        device.TimeoutMs = 8000;
        device.Options.AddRange([
            new() { Key = "EndpointUrl", Value = EndpointUrl },
            new() { Key = "ServerUri", Value = _security.ServerUri },
            new() { Key = "SecurityPolicy", Value = "Basic256Sha256" },
            new() { Key = "CertificateRef", Value = Reference },
            new() { Key = "TrustListRef", Value = Reference },
            new() { Key = "Acquisition", Value = "Subscribe" }
        ]);
        foreach (var tag in device.Tags) tag.Options.Add(new() { Key = "NamespaceUri", Value = PlantUri });
    }

    /// <summary>为单点注入坏质量或可疑质量，其他站和变量不受影响。</summary>
    public void SetLevelQuality(uint status) => Nodes.Update("Level", Level, status);

    /// <summary>模拟工程在线变更后相同地址的变量类型发生变化。</summary>
    public void ChangeLimitType() => Nodes.Update("Limit", (int)Limit, dataType: DataTypeIds.Int32);

    /// <summary>关闭端口以重现设备断线。</summary>
    public async Task StopAsync()
    {
        if (_server == null) return;
        var old = _server;
        _server = null;
        _previousWrites += old.Nodes?.Writes ?? 0;
        try { await old.StopAsync().ConfigureAwait(false); }
        finally { old.Dispose(); }
    }

    /// <summary>测试命名空间重新解析，保留相同证书和端点。</summary>
    public async Task RestartAsync(int padding = 2)
    {
        await StopAsync().ConfigureAwait(false);
        await StartServerAsync(padding).ConfigureAwait(false);
    }

    /// <summary>替换服务器密钥，不更新客户端的信任列表。</summary>
    public async Task RotateCertificateAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _security.Rotate();
        await StartServerAsync(0).ConfigureAwait(false);
    }

    /// <summary>仅用于测试站更换受信任的服务端证书。</summary>
    public void TrustRotatedCertificate() => _security.TrustCurrentServer();

    /// <summary>只开放加密端点，禁用所有外部发现注册。</summary>
    private async Task StartServerAsync(int padding)
    {
        var app = new ApplicationConfiguration(_telemetry)
        {
            ApplicationName = "SharpHMI Server", ApplicationType = ApplicationType.Server,
            ApplicationUri = _security.ServerUri, ProductUri = "urn:sharphmi:fixture",
            SecurityConfiguration = await _security.ServerSecurityAsync(_telemetry).ConfigureAwait(false),
            TransportConfigurations = [],
            TransportQuotas = new TransportQuotas { OperationTimeout = 5000 },
            ServerConfiguration = Configuration()
        };
        await app.ValidateAsync(ApplicationType.Server).ConfigureAwait(false);
        _server = new StationServer(padding);
        await _server.StartAsync(app).ConfigureAwait(false);
        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(l => l.Port == _port);
        if (!listeners.Any() || listeners.Any(l => !IPAddress.IsLoopback(l.Address)))
            throw new InvalidOperationException("UA 模拟器未正确绑定回环端口");
    }

    /// <summary>限制单次服务容量，以便在少量变量下复验批量拆分。</summary>
    private ServerConfiguration Configuration() => new()
    {
        BaseAddresses = [EndpointUrl],
        SecurityPolicies = [new ServerSecurityPolicy
        {
            SecurityMode = MessageSecurityMode.SignAndEncrypt, SecurityPolicyUri = SecurityPolicies.Basic256Sha256
        }],
        UserTokenPolicies = [new(UserTokenType.Anonymous), new(UserTokenType.UserName)],
        MaxRegistrationInterval = 0, MinPublishingInterval = 20, MinMetadataSamplingInterval = 20,
        OperationLimits = new OperationLimits { MaxNodesPerRead = 16, MaxNodesPerWrite = 8, MaxMonitoredItemsPerCall = 16 }
    };

    /// <summary>即使启动中断也应释放站点独占的资源。</summary>
    public async ValueTask DisposeAsync()
    {
        try { await StopAsync().ConfigureAwait(false); }
        finally { _security.Dispose(); }
    }
}
