using System.Security.Cryptography.X509Certificates;
using Opc.Ua;
using Opc.Ua.Client;

namespace Mugu.SharpHMI.OpcUa;

/// <summary>隔离官方 SDK 的发现、证书验证和会话激活，不允许自动注册证书。</summary>
internal sealed class UaConnector(UaSettings settings, IOpcUaCredentials source, ITelemetryContext telemetry) : IDisposable
{
    private CertificateIdentifier? _certificate;

    /// <summary>每次重建都从宿主重新提取凭据，允许信任列表轮换。</summary>
    internal async Task<ISession> OpenAsync(CancellationToken token)
    {
        var credentials = await source.ResolveAsync(settings.CertificateRef, settings.TrustListRef,
            settings.CredentialRef, token).ConfigureAwait(false);
        var identity = Identity(credentials);
        var app = await ConfigurationAsync(credentials, token).ConfigureAwait(false);
        var endpoint = await DiscoverAsync(app, identity.TokenType, token).ConfigureAwait(false);
        var factory = new DefaultSessionFactory(telemetry);
        return await factory.CreateAsync(app, endpoint, false, true, app.ApplicationName, 60000,
            identity, [], token).ConfigureAwait(false);
    }

    /// <summary>明确指定身份时，凭据缺失不能变成匿名访问。</summary>
    private UserIdentity Identity(OpcUaCredentials credentials)
    {
        if (settings.CredentialRef == null)
        {
            if (credentials.UserName != null || credentials.UserCertificate != null || !credentials.Password.IsEmpty)
                throw new ArgumentException("匿名 OPC UA 配置不能附带用户身份");
            return new UserIdentity();
        }
        if (credentials.UserCertificate is { HasPrivateKey: true } user && credentials.UserName == null)
            return new UserIdentity(user);
        if (credentials.UserCertificate == null && !string.IsNullOrWhiteSpace(credentials.UserName))
            return new UserIdentity(credentials.UserName, credentials.Password.Span);
        throw new InvalidOperationException("OPC UA 用户凭据不完整");
    }

    /// <summary>只使用宿主指定的应用证书目录，绑定 URI 必须来自证书本身。</summary>
    private async Task<ApplicationConfiguration> ConfigurationAsync(OpcUaCredentials credentials, CancellationToken token)
    {
        var security = Security(credentials);
        var client = _certificate = security.ApplicationCertificates[0];
        var cert = await client.LoadPrivateKeyExAsync(security.CertificatePasswordProvider,
            null, telemetry, token).ConfigureAwait(false);
        if (cert is not { HasPrivateKey: true } || cert.NotBefore.ToUniversalTime() > DateTime.UtcNow ||
            cert.NotAfter.ToUniversalTime() < DateTime.UtcNow)
            throw new InvalidOperationException("OPC UA 客户端应用证书缺失或不在有效期");
        var app = new ApplicationConfiguration(telemetry)
        {
            ApplicationName = "SharpHMI Client", ProductUri = "urn:sharphmi:opcua",
            ApplicationUri = X509Utils.GetApplicationUrisFromCertificate(cert).Single(),
            ApplicationType = ApplicationType.Client, SecurityConfiguration = security,
            TransportConfigurations = [], TransportQuotas = new() { OperationTimeout = settings.Timeout },
            ClientConfiguration = new() { DefaultSessionTimeout = 60000 }
        };
        await app.ValidateAsync(ApplicationType.Client, token).ConfigureAwait(false);
        return app;
    }

    /// <summary>显式部署的单证书可以省略指纹，多证书时强制选择。</summary>
    private static string Thumbprint(OpcUaCredentials credentials)
    {
        if (!string.IsNullOrWhiteSpace(credentials.CertificateThumbprint)) return credentials.CertificateThumbprint;
        var certs = Path.Combine(credentials.CertificateDirectory, "certs");
        var path = Directory.EnumerateFiles(certs, "*.der").Single();
        using var publicKey = X509CertificateLoader.LoadCertificateFromFile(path);
        return publicKey.Thumbprint;
    }

    /// <summary>信任列表、签发者和拒绝目录分离，不触碰系统证书存储。</summary>
    private static SecurityConfiguration Security(OpcUaCredentials credentials)
    {
        var trust = credentials.TrustDirectory;
        return new SecurityConfiguration
        {
            ApplicationCertificates = [new CertificateIdentifier
            {
                StoreType = "Directory", StorePath = credentials.CertificateDirectory,
                Thumbprint = Thumbprint(credentials), CertificateType = ObjectTypeIds.RsaSha256ApplicationCertificateType
            }],
            CertificatePasswordProvider = new CertificatePasswordProvider(credentials.PrivateKeyPassword.ToArray(), true),
            TrustedPeerCertificates = new() { StoreType = "Directory", StorePath = Path.Combine(trust, "trusted") },
            TrustedIssuerCertificates = new() { StoreType = "Directory", StorePath = Path.Combine(trust, "issuers") },
            RejectedCertificateStore = new() { StoreType = "Directory", StorePath = Path.Combine(trust, "rejected") },
            RejectSHA1SignedCertificates = true, MinimumCertificateKeySize = 2048,
            AutoAcceptUntrustedCertificates = false, AddAppCertToTrustedStore = false
        };
    }

    /// <summary>固定连接到配置 URL，不能根据未验证的发现响应跳转到其他主机。</summary>
    private async Task<ConfiguredEndpoint> DiscoverAsync(ApplicationConfiguration app, UserTokenType type,
        CancellationToken token)
    {
        using var discovery = await DiscoveryClient.CreateAsync(app, settings.Endpoint, ct: token).ConfigureAwait(false);
        var endpoints = await discovery.GetEndpointsAsync(null, token).ConfigureAwait(false);
        var description = endpoints.FirstOrDefault(e => Match(e, type))
            ?? throw new InvalidOperationException("OPC UA 服务器身份、端点或安全策略不匹配");
        description.EndpointUrl = settings.Endpoint.AbsoluteUri;
        var endpoint = new ConfiguredEndpoint(null, description, EndpointConfiguration.Create(app));
        var chain = Utils.ParseCertificateChainBlob(description.ServerCertificate, telemetry);
        try
        {
            if (chain.Count == 0 || !X509Utils.CompareApplicationUriWithCertificate(chain[0], description.Server.ApplicationUri))
                throw new InvalidOperationException("OPC UA 服务器证书与应用身份不符");
            await app.CertificateValidator.ValidateAsync(chain, endpoint, token).ConfigureAwait(false);
            app.CertificateValidator.ValidateDomains(chain[0], endpoint);
            return endpoint;
        }
        finally
        {
            foreach (var cert in chain) cert.Dispose();
        }
    }

    /// <summary>要求通道、应用身份和用户令牌同时可用。</summary>
    private bool Match(EndpointDescription endpoint, UserTokenType type) =>
        Uri.TryCreate(endpoint.EndpointUrl, UriKind.Absolute, out var url) && url == settings.Endpoint &&
        endpoint.SecurityMode == MessageSecurityMode.SignAndEncrypt && endpoint.SecurityPolicyUri == settings.Policy &&
        (settings.ServerUri.Length == 0 || endpoint.Server.ApplicationUri == settings.ServerUri) &&
        endpoint.UserIdentityTokens.Any(t => t.TokenType == type);

    /// <summary>先结束 SDK 会话，再释放本次连接打开的客户端私钥。</summary>
    public void Dispose() => _certificate?.DisposeCertificate();
}
