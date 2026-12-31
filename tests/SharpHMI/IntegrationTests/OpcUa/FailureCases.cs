using Mugu.SharpHMI;
using Mugu.SharpHMI.OpcUa;
using static OpcUaTests.Program;

namespace OpcUaTests;

/// <summary>隔离 SDK 内部故障，明确区分写前失效和已发未明。</summary>
internal static class FailureCases
{
    /// <summary>模拟可以精确决定失败阶段的通道。</summary>
    private sealed class BrokenLink(bool preflight) : IUaLink
    {
        public bool Healthy { get; private set; } = true;
        public OpcUaSubscriptionInfo? Revised => null;
        internal int Writes { get; private set; }

        /// <summary>替身不访问网络。</summary>
        public Task StartAsync(CancellationToken token) => Task.CompletedTask;
        /// <summary>允许站级采集取得确认用代次。</summary>
        public Task<UaRead> ReadAsync(ReadIntent intent, string? target, CancellationToken token) =>
            Task.FromResult(new UaRead(BatchKind.Full, [new DriverSample("Limit", (ushort)800)]));
        /// <summary>写前拒绝的场景不会访问发送路径。</summary>
        public Task<DriverWrite?> ValidateAsync(UaPoint point, CancellationToken token) =>
            preflight ? throw new IOException("预检断线") : Task.FromResult<DriverWrite?>(null);
        /// <summary>模拟请求被设备接收后连接中断。</summary>
        public Task<DriverWrite> SendAsync(UaPoint point, object value, CancellationToken token)
        {
            Writes++;
            throw new IOException("应答丢失");
        }
        /// <summary>关闭后的会话永不复用。</summary>
        public ValueTask DisposeAsync() { Healthy = false; return ValueTask.CompletedTask; }
    }

    /// <summary>重连时不能自动重放未决请求或使用过期确认。</summary>
    public static async Task Write_LostResponse_PreservesUnknownAndNeverReplays()
    {
        var device = new Device { AllowWrites = true, Driver = "OpcUa", Options = {
            new() { Key = "EndpointUrl", Value = "opc.tcp://127.0.0.1:4840/Plant" },
            new() { Key = "CertificateRef", Value = "Local" }, new() { Key = "TrustListRef", Value = "Trusted" } },
            Tags = { new Tag { Id = "Limit", Address = "s=Limit", Access = "ReadWrite",
                Options = { new() { Key = "NamespaceUri", Value = "urn:plant" } } } } };
        foreach (var preflight in new[] { true, false })
        {
            var a = new BrokenLink(preflight);
            var b = new BrokenLink(preflight);
            await using var driver = new OpcUaDriver(new UaSettings(device), () => a.Healthy ? a : b);
            var baseline = await driver.Read();
            var answer = await driver.Write(device.Tags.Single(), (ushort)855);
            Check(answer.State == (preflight ? DriverWriteState.NotSent : DriverWriteState.Unknown));
            Check((await driver.Read()).Epoch > baseline.Epoch);
            Check((await driver.Write(device.Tags.Single(), (ushort)855, baseline.Epoch)).State == DriverWriteState.NotSent);
            Check(a.Writes == (preflight ? 0 : 1) && b.Writes == 0);
        }
    }
}
