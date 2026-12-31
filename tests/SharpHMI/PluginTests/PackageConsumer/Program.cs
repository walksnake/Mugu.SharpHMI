using Microsoft.Extensions.DependencyInjection;
using Mugu.SharpHMI;

// 只通过发布目录内的清单发现协议，避免对驱动程序集的显式调用掩盖缺包。
var services=new ServiceCollection().AddLogging();
Composition.Discover(services,Path.Combine(AppContext.BaseDirectory,"HmiPlugins"));
await using var host=services.BuildServiceProvider();
var providers=host.GetServices<IDriverProvider>().ToArray();
string[] expected=["McTcp","SlmpTcp","FinsUdp","S7Classic","TwinCatAds","OpcUa"];
foreach(var name in expected)
    if(providers.Count(x=>x.Supports(name))!=1) throw new InvalidDataException($"驱动数量错误 {name}");
if(providers.Length!=5) throw new InvalidDataException("意外的插件数量");
