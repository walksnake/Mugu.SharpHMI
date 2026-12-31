using Mugu.SharpHMI;

/// <summary>隔离清单装配检查，无需启动协议插件。</summary>
internal static partial class Program
{
    /// <summary>同名异站只认本站已安装地址，空表不参与轮询。</summary>
    private static void Resolve_VerifiedSubset_UsesInstalledAddresses()
    {
        var catalog = new PointCatalog();
        var first = new PointDefinition("left.X20", "X20", "Bool");
        var other = first with { Key = "right.X20" };
        catalog.Add([first, other]);
        var site = new VerifiedStation("left", "localhost", 1, [], new() { ["X20"] = "X10" });
        var device = site.CreateReadOnly("Memory");
        catalog.Install(device, [], site.Addresses);
        var right = new Device { Id = "right", Driver = "Memory", AllowWrites = false };
        catalog.Install(right, [], new Dictionary<string, string>());
        if (PointCatalog.Resolve(device, first).ToString() != "X20 → X10" ||
            PointCatalog.Resolve(right, other).Installed != null || device.AllowWrites)
            throw new InvalidOperationException("核准地址与实际装载不符");
        try { (site with { Addresses = null! }).CreateReadOnly("Memory"); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("缺失核准表应拒绝建站");
    }
}
