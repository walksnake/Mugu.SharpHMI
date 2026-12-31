using System.Text;
using Mugu.SharpHMI;
using Mugu.SharpHMI.OpcUa;
using Mugu.SharpHMI.TestFixtures.OpcUa;
using static OpcUaTests.Program;

namespace OpcUaTests;

/// <summary>只用夹具生成的临时应用证书和合成凭据。</summary>
internal static class SecurityCases
{
    /// <summary>用独立信任列表或用户凭据模拟宿主凭据管理器。</summary>
    private sealed class Source(string? user = null, bool trusted = true) : IOpcUaCredentials
    {
        /// <summary>错误信任列表位于该测试夹具内，结束时一起回收。</summary>
        public async ValueTask<OpcUaCredentials> ResolveAsync(string certificateRef, string trustListRef,
            string? credentialRef, CancellationToken token)
        {
            var app = await new DirectoryCredentials().ResolveAsync(certificateRef, trustListRef, null, token);
            return new OpcUaCredentials
            {
                CertificateDirectory = app.CertificateDirectory,
                TrustDirectory = trusted ? app.TrustDirectory : Path.Combine(app.TrustDirectory, "not-trusted"),
                UserName = user, Password = user == null ? [] : Encoding.UTF8.GetBytes("fixture-only")
            };
        }
    }

    /// <summary>不允许在未知服务器或服务器 URI 不匹配时建立有效会话。</summary>
    public static async Task Connect_TrustAndServerIdentity_RefusesInvalidPeer()
    {
        await using var station = await UaStation.StartAsync();
        var device = Settings(station);
        await using var rejected = Create(device, new Source(trusted: false));
        var error = await ThrowsAsync<IOException>(() => rejected.Read());
        Check(error.Message.Contains("BadCertificateUntrusted"));
        device.Options.Single(o => o.Key == "ServerUri").Value = "urn:other";
        await using var other = Create(device);
        await ThrowsAsync<IOException>(() => other.Read());
        Check(station.WriteCount == 0);
    }

    /// <summary>没有凭据或身份验证失败时不允许隐式切换成匿名。</summary>
    public static async Task Activate_WrongUser_NeverFallsBackToAnonymous()
    {
        await using var station = await UaStation.StartAsync();
        var device = Settings(station);
        device.Options.Add(new() { Key = "CredentialRef", Value = "local-credentials" });
        await using var missing = Create(device);
        await ThrowsAsync<IOException>(() => missing.Read());
        await using var invalid = Create(device, new Source("invalid"));
        var error = await ThrowsAsync<IOException>(() => invalid.Read());
        Check(!error.ToString().Contains("fixture-only") && station.WriteCount == 0);
        await using var allowed = Create(device, new Source("operator"));
        Check((await allowed.Read()).Sample("Level").Quality == PointQuality.Good);
    }

    /// <summary>更新公钥不能沿用同名服务器的旧信任，显式导入后新会话才可成功。</summary>
    public static async Task Connect_CertificateRotation_RequiresNewTrust()
    {
        await using var station = await UaStation.StartAsync();
        var device = Settings(station);
        await using (var original = Create(device)) Check((await original.Read()).Samples.Count == 2);
        await station.RotateCertificateAsync();
        await using var client = Create(device);
        var error = await ThrowsAsync<IOException>(() => client.Read());
        Check(error.Message.Contains("BadCertificateUntrusted"));
        station.TrustRotatedCertificate();
        Check((await client.Read()).Sample("Level").Quality == PointQuality.Good);
    }

    /// <summary>拒绝未加密通道和不稳定地址，不需要启动服务器。</summary>
    public static async Task Parse_DowngradeOrInvalidNode_RejectsBeforeConnect()
    {
        var device = new Device { Driver = "OpcUa", Options = {
            new() { Key = "EndpointUrl", Value = "opc.tcp://127.0.0.1:4840/Plant" },
            new() { Key = "CertificateRef", Value = "Local" }, new() { Key = "TrustListRef", Value = "Trusted" },
            new() { Key = "SecurityMode", Value = "None" } },
            Tags = { new Tag { Id = "A", Address = "s=Level",
                Options = { new() { Key = "NamespaceUri", Value = "urn:test" } } } } };
        await ThrowsAsync<ArgumentException>(() => Task.FromResult(Create(device)));
        device.Options[^1].Value = "SignAndEncrypt";
        foreach (var address in new[] { "ns=2;s=Level", "Tank", "i=-1", "i=4294967296", "g=wrong", "s=" })
        {
            device.Tags[0].Address = address;
            await ThrowsAsync<ArgumentException>(() => Task.FromResult(Create(device)));
        }
        device.Tags[0].Address = "s=Level";
        device.Options[0].Value = "opc.tcp://user:password@127.0.0.1:4840/";
        await ThrowsAsync<ArgumentException>(() => Task.FromResult(Create(device)));
    }
}
