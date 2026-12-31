using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Mugu.SharpHMI;

/// <summary>每个宿主拥有一套服务。受信程序集通过清单发现，按应用释放。</summary>
public sealed class Composition : IAsyncDisposable
{
    private readonly ServiceProvider _container;

    /// <summary>初始化不启动任何设备。允许宿主添加算法、策略、时钟与日志。</summary>
    public Composition(IEnumerable<string> names, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        foreach (var name in names)
            Register(services, Assembly.Load(new AssemblyName(name)));
        configure?.Invoke(services);
        _container = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// <summary>配置仅允许应用目录内的清单，插件需共享相同的契约程序集。</summary>
    public static void Discover(IServiceCollection services, string directory)
    {
        if (!Directory.Exists(directory)) return;
        var plugins = Directory.EnumerateFiles(directory, "*.hmi.json").Select(ReadManifest).ToDictionary(m => m.Id);
        var loaded = new HashSet<string>();
        while (loaded.Count < plugins.Count)
        {
            var next = plugins.Values.FirstOrDefault(m => !loaded.Contains(m.Id) && m.Requires.All(loaded.Contains))
                ?? throw new InvalidDataException("插件依赖缺失或存在环路");
            Register(services, Load(directory, next));
            loaded.Add(next.Id);
        }
    }

    /// <summary>包依赖由宿主解析，避免重复加载凭据接口及其 SDK。旧版独立插件仍读取本目录文件。</summary>
    private static Assembly Load(string directory, Manifest manifest)
    {
        if (manifest.Package)
        {
            if (manifest.Id + ".dll" != manifest.Assembly || manifest.Id.IndexOfAny([',','/','\\']) >= 0)
                throw new InvalidDataException("程序集和包清单不匹配");
            return Assembly.Load(new AssemblyName(manifest.Id));
        }
        using var stream = File.OpenRead(Path.Combine(directory, manifest.Assembly));
        return AssemblyLoadContext.Default.LoadFromStream(stream);
    }

    /// <summary>拒绝跨目录路径和不兼容版本，防止误加载。</summary>
    private static Manifest ReadManifest(string path)
    {
        var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path));
        if (m == null || m.Contract != 1 || string.IsNullOrWhiteSpace(m.Id) || m.Requires is null ||
            Path.GetFileName(m.Assembly) != m.Assembly || !m.Assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"插件清单无效 {path}");
        return m;
    }

    /// <summary>只扫描公开实现，构造参数交给依赖注入解析。</summary>
    private static void Register(IServiceCollection services, Assembly assembly)
    {
        Type[] contracts = [typeof(IDriverProvider), typeof(IPointFunction), typeof(IPointOperation)];
        foreach (var type in assembly.ExportedTypes.Where(t => t.IsClass && !t.IsAbstract))
            foreach (var contract in contracts.Where(t => t.IsAssignableFrom(type)))
                services.AddSingleton(contract, type);
    }

    /// <summary>创建的引擎由调用方先于容器停止。</summary>
    public HmiEngine Create(HmiSettings settings) => ActivatorUtilities.CreateInstance<HmiEngine>(_container, settings);

    /// <summary>释放由容器持有的插件资源。</summary>
    public ValueTask DisposeAsync() => _container.DisposeAsync();

    /// <summary>依赖顺序由清单决定，避免硬编码插件实现。</summary>
    private sealed record Manifest(string Id, int Contract, string Assembly, string[] Requires, bool Package = false);
}
