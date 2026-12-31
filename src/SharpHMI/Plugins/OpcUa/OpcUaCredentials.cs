using System.Security.Cryptography.X509Certificates;

namespace Mugu.SharpHMI.OpcUa;

/// <summary>由宿主提供本地受控目录及用户身份。凭据只在创建会话期间被使用。</summary>
public interface IOpcUaCredentials
{
    /// <summary>收到的是引用名，禁止把明文密码写入点表和诊断信息。</summary>
    ValueTask<OpcUaCredentials> ResolveAsync(string certificateRef, string trustListRef,
        string? credentialRef, CancellationToken token);
}

/// <summary>不使用记录类型，防止日志自动生成包含凭据的字符串。</summary>
public sealed class OpcUaCredentials
{
    public required string CertificateDirectory { get; init; }
    public required string TrustDirectory { get; init; }
    public string? CertificateThumbprint { get; init; }
    public ReadOnlyMemory<byte> PrivateKeyPassword { get; init; }
    public string? UserName { get; init; }
    public ReadOnlyMemory<byte> Password { get; init; }
    public X509Certificate2? UserCertificate { get; init; }
}

/// <summary>默认只支持匿名应用，所有密钥都由事先部署的目录提供。</summary>
public sealed class DirectoryCredentials : IOpcUaCredentials
{
    /// <summary>不在连接时自动生成或接受证书。</summary>
    public ValueTask<OpcUaCredentials> ResolveAsync(string certificateRef, string trustListRef,
        string? credentialRef, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (credentialRef is not null) throw new InvalidOperationException("未配置 OPC UA 身份提供者");
        return ValueTask.FromResult(new OpcUaCredentials
        {
            CertificateDirectory = Path.Combine(Location(certificateRef), "own"),
            TrustDirectory = Location(trustListRef)
        });
    }

    /// <summary>标识仅允许简单名称，不能用相对或绝对路径横跨应用边界。</summary>
    private static string Location(string name)
    {
        if (name.Length is 0 or > 128 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '_' and not '-'))
            throw new ArgumentException("OPC UA 证书引用名无效");
        return Path.Combine(AppContext.BaseDirectory, "OpcUaPki", name);
    }
}
