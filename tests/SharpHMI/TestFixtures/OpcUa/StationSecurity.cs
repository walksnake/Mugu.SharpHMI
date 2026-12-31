using System.Security.Cryptography.X509Certificates;
using Opc.Ua;

namespace Mugu.SharpHMI.TestFixtures.OpcUa;

/// <summary>每个测试站独占一对应用证书。信任文件只存在示例自身的临时目录。</summary>
internal sealed class StationSecurity : IDisposable
{
    internal string Reference { get; } = "Fixture" + Guid.NewGuid().ToString("N");
    internal string ServerUri => "urn:sharphmi:server:" + Reference;
    internal string Folder => Path.Combine(AppContext.BaseDirectory, "OpcUaPki", Reference);
    private X509Certificate2 _server;
    private readonly X509Certificate2 _client;

    /// <summary>在首次建连前双向分发公钥，不能通过自动接受未知证书来通过测试。</summary>
    internal StationSecurity()
    {
        _client = Create("SharpHMI Client", "urn:sharphmi:client:" + Reference);
        _server = Create("SharpHMI Server", ServerUri);
        Trust(Folder, _server);
        Trust(Path.Combine(Folder, "server"), _client);
    }

    /// <summary>显式加入回环地址，主机名验证仍走 SDK 的正式路径。</summary>
    private static X509Certificate2 Create(string name, string uri) =>
        CertificateFactory.CreateCertificate(uri, name, "CN=" + name,
            ["127.0.0.1", "localhost", Environment.MachineName]).SetRSAKeySize(2048).CreateForRSA();

    /// <summary>受信任目录只包含指定对端，拒绝列表独立存放。</summary>
    private static void Trust(string path, X509Certificate2 cert)
    {
        var folder = Directory.CreateDirectory(Path.Combine(path, "trusted", "certs"));
        File.WriteAllBytes(Path.Combine(folder.FullName, cert.Thumbprint + ".der"), cert.RawData);
    }

    /// <summary>测试设备更新证书后继续使用原应用 URI，客户端必须按新公钥重新信任。</summary>
    internal void Rotate()
    {
        var replacement = Create("SharpHMI Server", ServerUri);
        _server.Dispose();
        _server = replacement;
    }

    /// <summary>模拟管理员在已核验后把新证书显式加入测试站的信任目录。</summary>
    internal void TrustCurrentServer() => Trust(Folder, _server);

    /// <summary>重启服务器时保留实例身份，使用独立私钥实例以便 SDK 释放。</summary>
    internal async Task<SecurityConfiguration> ServerSecurityAsync(ITelemetryContext telemetry)
    {
        var root = Path.Combine(Folder, "server");
        var client = new CertificateIdentifier { StoreType = "Directory", StorePath = Path.Combine(Folder, "own") };
        using var clientStore = client.OpenStore(telemetry);
        if ((await clientStore.FindByThumbprintAsync(_client.Thumbprint).ConfigureAwait(false)).Count == 0)
            await clientStore.AddAsync(_client).ConfigureAwait(false);
        var identifier = new CertificateIdentifier
        {
            StoreType = "Directory", StorePath = Path.Combine(root, "own"),
            SubjectName = _server.Subject, Thumbprint = _server.Thumbprint,
            CertificateType = ObjectTypeIds.RsaSha256ApplicationCertificateType
        };
        using var store = identifier.OpenStore(telemetry);
        if ((await store.FindByThumbprintAsync(_server.Thumbprint).ConfigureAwait(false)).Count == 0)
            await store.AddAsync(_server).ConfigureAwait(false);
        await identifier.FindAsync(true, ServerUri, telemetry).ConfigureAwait(false);
        return new SecurityConfiguration
        {
            ApplicationCertificates = [identifier],
            TrustedPeerCertificates = new() { StoreType = "Directory", StorePath = Path.Combine(root, "trusted") },
            TrustedIssuerCertificates = new() { StoreType = "Directory", StorePath = Path.Combine(root, "issuers") },
            RejectedCertificateStore = new() { StoreType = "Directory", StorePath = Path.Combine(root, "rejected") },
            AutoAcceptUntrustedCertificates = false, RejectSHA1SignedCertificates = true,
            AddAppCertToTrustedStore = false, MinimumCertificateKeySize = 2048
        };
    }

    /// <summary>只清理当前实例创建的测试目录，不遍历宿主其他证书。</summary>
    public void Dispose()
    {
        _server.Dispose();
        _client.Dispose();
        if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
    }
}
