using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Mugu.SharpHMI.Native;

namespace Mugu.SharpHMI.Fins;

/// <summary>仅按显式的 CS/CJ FINS 节点路由组帧，不从主机地址推测节点。</summary>
public sealed class FinsProvider(TimeProvider? time = null) : IDriverProvider
{
    private readonly FinsPool _pool = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>仅接受 UDP 入口，不自动切换 TCP。</summary>
    public bool Supports(string driver) => driver == "FinsUdp";
    public bool? UsesHostPort => true;

    /// <summary>在打开套接字前验证节点、内存区和最大数据报。</summary>
    public IPointDriver Create(Device device)
    {
        if (!Supports(device.Driver) || device.Port is < 1 or > 65535 || device.TimeoutMs < 1)
            throw new ArgumentException("FINS 需要有效端口和正超时。");
        var options = new ProtocolOptions(device.Options, "Profile", "LocalAddress", "LocalPort", "SourceNode",
            "SourceNetwork", "SourceUnit", "DestinationNode", "DestinationNetwork", "DestinationUnit", "Gct",
            "WordOrder", "MaxWords", "MaxBits", "MaxDatagram", "AllowDmBitWrite", "LateGuardMs");
        if (options.Get("Profile", "CsCj") != "CsCj") throw new ArgumentException("FINS 仅支持 CsCj 内存区。");
        var source = Route(options, "Source");
        var target = Route(options, "Destination");
        if (source.AsSpan().SequenceEqual(target)) throw new ArgumentException("FINS 源与目标不能相同。");
        var local = new IPEndPoint(Address(options.Required("LocalAddress")), options.Number("LocalPort", 9600, 0, 65535));
        var remote = new IPEndPoint(Address(device.Host), device.Port);
        var frame = new FinsFrame(target, source, (byte)options.Number("Gct", 2, 0, 7));
        var plan = Compile(device, options);
        int guard = options.Number("LateGuardMs", 3000, 1, 600000);
        var wire = new FinsWire(_pool, local, remote, frame, guard, _time);
        return new NativeDriver(device, $"FINS/{remote}/{Convert.ToHexString(target)}", plan, wire, _time);
    }

    /// <summary>限制为明确的单播 IPv4 端点，不解析其他适配器、广播或组播。</summary>
    private static IPAddress Address(string text)
    {
        if (!IPAddress.TryParse(text, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
            ip.GetAddressBytes()[0] is 0 or >= 224 || !string.Equals(ip.ToString(), text, StringComparison.Ordinal))
            throw new ArgumentException($"需要明确的单播 IPv4 地址，收到 {text}。");
        return ip;
    }

    /// <summary>节点不能使用广播值，源和目标的网络与单元独立设置。</summary>
    private static byte[] Route(ProtocolOptions options, string prefix)
        => [(byte)options.Number(prefix + "Network", 0, 0, 127), (byte)options.Number(prefix + "Node", 0, 1, 254),
            (byte)options.Number(prefix + "Unit", 0, 0, 255)];

    /// <summary>根据申请与响应的最大开销限制分组，按较小帧保证跨路由传输。</summary>
    private static NativePlan Compile(Device device, ProtocolOptions options)
    {
        int budget = options.Number("MaxDatagram", 1200, 20, 1472) - 18;
        int words = Math.Min(budget / 2, options.Number("MaxWords", 490, 1, 990));
        int bits = Math.Min(budget, options.Number("MaxBits", 990, 1, 990));
        string order = options.Get("WordOrder", "");
        if (order is not ("LowFirst" or "HighFirst" or "")) throw new ArgumentException("WordOrder 无效。");
        if (!bool.TryParse(options.Get("AllowDmBitWrite", "False"), out bool dmBits))
            throw new ArgumentException("AllowDmBitWrite 必须为布尔值。");
        return new NativePlan(device, words, bits, tag => new NativePoint(tag, Parse(tag, dmBits), false, order));
    }

    /// <summary>只接受 CS/CJ 常用区，AR 只读，DM 位写须单独核准。</summary>
    private static NativeAddress Parse(Tag tag, bool dmBits)
    {
        var text = tag.Address.ToUpperInvariant();
        int prefix = text.TakeWhile(char.IsAsciiLetter).Count();
        (string area, int code, int max) = text[..prefix] switch
        {
            "D" or "DM" => ("D", 0x82, 32767), "CIO" => ("CIO", 0xb0, 6143),
            "W" or "WR" => ("W", 0xb1, 511), "H" or "HR" => ("H", 0xb2, 511),
            "A" or "AR" => ("A", 0xb3, 447), _ => throw new ArgumentException("未知 FINS 内存区。")
        };
        var parts = text[prefix..].Split('.');
        int word = int.Parse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture);
        if (parts.Length > 2 || word > max) throw new ArgumentException("FINS 字地址越界。");
        if (area == "A" && tag.Access != "ReadOnly") throw new ArgumentException("AR 辅助区只读。");
        if (parts.Length == 1) return new(area, (byte)code, word, max, false);
        int bit = int.Parse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture);
        if (bit > 15) throw new ArgumentException("FINS 位号超出 0 至 15。");
        if (area == "D" && !dmBits && tag.Access != "ReadOnly")
            throw new ArgumentException("DM 位写需用 AllowDmBitWrite 显式开放。");
        return new(area, (byte)(code - 0x80), word * 16 + bit, max * 16 + 15, true);
    }
}
