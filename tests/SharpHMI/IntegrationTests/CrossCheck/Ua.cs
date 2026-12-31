using Mugu.SharpHMI;
using Mugu.SharpHMI.OpcUa;

namespace CrossCheck;

internal static partial class Program
{
    /// <summary>同一端点先以空信任库连接，随后用独立签发的客户端证书进行加密订阅。</summary>
    private static async Task UaAsync(int port, string reference, CancellationToken token)
    {
        var device = Station("OpcUa", null, ("EndpointUrl", $"opc.tcp://127.0.0.1:{port}/Plant"),
            ("ServerUri", "urn:cross:server"), ("SecurityPolicy", "Basic256Sha256"), ("CertificateRef", reference),
            ("TrustListRef", reference), ("Acquisition", "Subscribe"), ("PublishingMs", "100"));
        device.Tags.AddRange([Point("Level", "s=Level", writable: true), Point("Limit", "s=Limit", writable: true)]);
        foreach (var tag in device.Tags) tag.Options.Add(new() { Key = "NamespaceUri", Value = "urn:cross:plant" });
        await RejectUnknownAsync(device, reference, token);
        await using var driver = (IDetailedPointDriver)new OpcUaProvider().Create(device);
        var baseline = await driver.AcquireAsync(ReadIntent.Baseline, null, token);
        Equal(baseline, "Level", (ushort)0x1234);
        Equal(baseline, "Limit", (ushort)800);
        var blocked = await driver.WriteOnceAsync(device.Tags[0], (ushort)5, driver.Epoch, Guid.NewGuid(), token);
        if (blocked.State != DriverWriteState.NotSent) throw new InvalidDataException("未阻止写入只读节点");
        await WriteAsync(driver, device.Tags[1], (ushort)855, token);
        await WaitForChangeAsync(driver, token);
    }

    /// <summary>只接受明确的不受信拒绝，连接超时或鉴权失败不能代替证书验证。</summary>
    private static async Task RejectUnknownAsync(Device device, string reference, CancellationToken token)
    {
        var trust = device.Options.Single(o => o.Key == "TrustListRef");
        trust.Value = reference + "_empty";
        await using var driver = (IDetailedPointDriver)new OpcUaProvider().Create(device);
        try { await driver.AcquireAsync(ReadIntent.Baseline, null, token); }
        catch (IOException error) when (error.Message.Contains("BadCertificateUntrusted"))
        {
            trust.Value = reference;
            return;
        }
        throw new InvalidDataException("未信任的证书被接受");
    }

    /// <summary>仅排空回调缓存，主动读到新值不能证明订阅正常。</summary>
    private static async Task WaitForChangeAsync(IDetailedPointDriver driver, CancellationToken token)
    {
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(150, token);
            var batch = await driver.AcquireAsync(ReadIntent.Drain, null, token);
            if (batch.Kind != BatchKind.Delta || !batch.Samples.Any(p => p.Id == "Level" && p.Value is (ushort)0x5678))
                continue;
            Equal(batch, "Level", (ushort)0x5678);
            return;
        }
        throw new TimeoutException("未得到第三方服务端变更通知");
    }
}
