using Opc.Ua;

namespace Mugu.SharpHMI.OpcUa;

/// <summary>在开始通信前冻结端点与安全策略，禁止发现过程自动降级。</summary>
internal sealed class UaSettings
{
    internal Uri Endpoint { get; }
    internal string Policy { get; }
    internal string ServerUri { get; }
    internal string CertificateRef { get; }
    internal string TrustListRef { get; }
    internal string? CredentialRef { get; }
    internal int Timeout { get; }
    internal bool Subscribe { get; }
    internal bool AllowWrites { get; }
    internal int PublishMs { get; }
    internal int SampleMs { get; }
    internal int QueueSize { get; }
    internal int BatchSize { get; }
    internal int BufferSize { get; }
    internal UaPoint[] Points { get; }

    /// <summary>限制为明确的 UA TCP 安全端点和已验证标量配置。</summary>
    internal UaSettings(Device device)
    {
        var options = new ProtocolOptions(device.Options, "EndpointUrl", "ServerUri", "SecurityMode", "SecurityPolicy",
            "CertificateRef", "TrustListRef", "CredentialRef", "Acquisition", "PublishingMs", "SamplingMs",
            "QueueSize", "BatchSize", "BufferSize");
        Endpoint = ParseEndpoint(options.Required("EndpointUrl"));
        Policy = ParsePolicy(options);
        ServerUri = options.Get("ServerUri", "");
        CertificateRef = options.Required("CertificateRef");
        TrustListRef = options.Required("TrustListRef");
        CredentialRef = options.Get("CredentialRef", "") is { Length: > 0 } key ? key : null;
        Subscribe = options.Get("Acquisition", "Poll") switch
        {
            "Poll" => false, "Subscribe" => true, _ => throw new ArgumentException("OPC UA 采集方式无效")
        };
        Timeout = device.TimeoutMs > 0 ? device.TimeoutMs : throw new ArgumentException("OPC UA 超时无效");
        AllowWrites = device.AllowWrites;
        PublishMs = options.Number("PublishingMs", Math.Clamp(device.PollIntervalMs, 50, 1000), 10, 60000);
        SampleMs = options.Number("SamplingMs", PublishMs, 10, 60000);
        QueueSize = options.Number("QueueSize", 32, 1, 4096);
        BatchSize = options.Number("BatchSize", 128, 1, 4096);
        BufferSize = options.Number("BufferSize", 256, 1, 16384);
        Points = ParsePoints(device);
    }

    /// <summary>严格要求地址包括端口，不借用 Modbus 的设备端口默认值。</summary>
    private static Uri ParseEndpoint(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme != "opc.tcp" ||
            url.Port is < 1 or > 65535 || url.Host == "" || url.UserInfo != "" || url.Fragment != "" || url.Query != "")
            throw new ArgumentException("OPC UA 端点必须使用 opc.tcp 和明确的端口");
        return url;
    }

    /// <summary>只接受受支持的 RSA 加密策略。</summary>
    private static string ParsePolicy(ProtocolOptions options)
    {
        if (options.Get("SecurityMode", "SignAndEncrypt") != "SignAndEncrypt")
            throw new ArgumentException("OPC UA 要求 SignAndEncrypt");
        return options.Get("SecurityPolicy", "Basic256Sha256") switch
        {
            "Basic256Sha256" => SecurityPolicies.Basic256Sha256,
            "Aes128_Sha256_RsaOaep" => SecurityPolicies.Aes128_Sha256_RsaOaep,
            "Aes256_Sha256_RsaPss" => SecurityPolicies.Aes256_Sha256_RsaPss,
            _ => throw new ArgumentException("OPC UA 安全策略不支持")
        };
    }

    /// <summary>同一节点不能声明多个可写别名，健康度要求至少有一个读取目标。</summary>
    private static UaPoint[] ParsePoints(Device device)
    {
        var points = device.Tags.Select(tag => new UaPoint(tag)).ToArray();
        if (!points.Any(p => p.Readable) || points.Select(p => p.Id).Distinct().Count() != points.Length)
            throw new ArgumentException("OPC UA 点名重复或缺少读取目标");
        if (points.Where(p => p.Writable).GroupBy(p => p.Key).Any(g => g.Count() > 1))
            throw new ArgumentException("OPC UA 可写节点重复");
        return points;
    }
}
