using Mugu.SharpHMI;
using Mugu.SharpHMI.Slave;
using Mugu.SharpHMI.TestFixtures.MelsecFins;
using Mugu.SharpHMI.TestFixtures.OpcUa;
using Mugu.SharpHMI.TestFixtures.S7;
using Mugu.SharpHMI.TestFixtures.TwinCatAds;

namespace ProtocolDemo;

/// <summary>所有站都走本机套接字，业务界面通过引擎读取反馈。</summary>
internal sealed class Plant : IAsyncDisposable
{
    internal S7Station Siemens { get; } = new() { Level=720, Limit=800 };
    internal FinsSlave Omron { get; } = new();
    internal MitsubishiSlave Mc { get; } = new();
    internal MitsubishiSlave Slmp { get; } = new();
    internal ModbusSlave Legacy { get; } = new();
    internal AdsStation Ads { get; private set; } = null!;
    internal UaStation Ua { get; private set; } = null!;

    /// <summary>先启动全部监听端，再让全局点表冻结配置。</summary>
    internal async Task StartAsync(IEnumerable<Device> devices)
    {
        Omron.Words[100]=485;
        Mc.Words[100]=655;
        Slmp.Words[100]=520;
        Legacy.Inputs[0]=370;
        Omron.Words[101]=Mc.Words[101]=Slmp.Words[101]=Legacy.Holdings[1]=800;
        Ads = await AdsStation.StartAsync().ConfigureAwait(false);
        Ua = await UaStation.StartAsync().ConfigureAwait(false);
        Ads.Level=610;
        Ua.Level=435;
        var map = devices.ToDictionary(d=>d.Id);
        map["Siemens"].Port=Siemens.Port;
        map["Omron"].Port=Omron.Port;
        map["Mc"].Port=Mc.Port;
        map["Slmp"].Port=Slmp.Port;
        map["Legacy"].Port=Legacy.Port;
        Ads.Configure(map["Ads"]);
        Ua.Configure(map["Ua"]);
    }

    /// <summary>写入次数由服务端独立计数，重发不能被相同的末值掩盖。</summary>
    internal int Count(string id) => id switch
    {
        "Siemens"=>Siemens.WriteCount, "Omron"=>Omron.WriteCount, "Mc"=>Mc.WriteCount,
        "Slmp"=>Slmp.WriteCount, "Legacy"=>Legacy.WriteCount, "Ads"=>Ads.WriteCount, "Ua"=>Ua.WriteCount,
        _=>throw new ArgumentException(id)
    };

    /// <summary>在引擎关闭后回收监听器与临时证书。</summary>
    public async ValueTask DisposeAsync()
    {
        Legacy.Dispose();
        var tasks = new List<Task> { Siemens.DisposeAsync().AsTask(), Omron.DisposeAsync().AsTask(),
            Mc.DisposeAsync().AsTask(), Slmp.DisposeAsync().AsTask() };
        if (Ads != null) tasks.Add(Ads.DisposeAsync().AsTask());
        if (Ua != null) tasks.Add(Ua.DisposeAsync().AsTask());
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }
}
