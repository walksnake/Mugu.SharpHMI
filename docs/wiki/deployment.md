# NuGet 安装与部署检查

[SharpHMI Wiki](README.md)　/　15

应用统一从 NuGet.org 安装 SharpHMI，以下示例使用 **1.0.0-preview.3**。开发机需要 .NET 10 SDK，WPF 应用的目标框架为 `net10.0-windows`，并启用 `UseWPF`。只使用基础界面和 Modbus 时，安装一个主包即可。

## 1. 按功能选择包

在应用的 `.csproj` 所在目录执行。这里显式给出 NuGet.org，避免受仓库默认离线设置或其他包源影响。新建应用请先看[三个完整文件](project.md)。

~~~powershell
dotnet add package Mugu.SharpHMI.Wpf --version 1.0.0-preview.3 --source https://api.nuget.org/v3/index.json
~~~

下面以 S7 和本地生产管理为例。按设备需求选择相应行，不用安装全部驱动。

~~~powershell
dotnet add package Mugu.SharpHMI.S7 --version 1.0.0-preview.3 --source https://api.nuget.org/v3/index.json
dotnet add package Mugu.SharpHMI.Production.Wpf --version 1.0.0-preview.3 --source https://api.nuget.org/v3/index.json
dotnet add package Mugu.SharpHMI.Storage.Sqlite --version 1.0.0-preview.3 --source https://api.nuget.org/v3/index.json
~~~

如果手工编辑项目文件，使用以下等价的 `ItemGroup`。与上面的命令选一种方式，避免在同一工程重复声明包。

~~~xml
<ItemGroup>
    <PackageReference Include="Mugu.SharpHMI.Wpf" Version="1.0.0-preview.3" />
    <PackageReference Include="Mugu.SharpHMI.S7" Version="1.0.0-preview.3" />
    <PackageReference Include="Mugu.SharpHMI.Production.Wpf" Version="1.0.0-preview.3" />
    <PackageReference Include="Mugu.SharpHMI.Storage.Sqlite" Version="1.0.0-preview.3" />
</ItemGroup>
~~~

## 2. 全部 16 个 NuGet 包

下表链接到这一版本的包页。“随主包”包括间接依赖。独立开发驱动可以只引用契约包，不需要 WPF。

| 包名 | 功能 | 何时引用 |
| --- | --- | --- |
| [Mugu.SharpHMI.Wpf](https://www.nuget.org/packages/Mugu.SharpHMI.Wpf/1.0.0-preview.3) | WPF 资源、绑定、命令 | 基础入口 |
| [Mugu.SharpHMI.Abstractions](https://www.nuget.org/packages/Mugu.SharpHMI.Abstractions/1.0.0-preview.3) | 点表、驱动与运算契约 | 随主包，开发独立插件时可直接引用 |
| [Mugu.SharpHMI.Core](https://www.nuget.org/packages/Mugu.SharpHMI.Core/1.0.0-preview.3) | 采集、计算与写入协调 | 随主包，独立宿主可直接引用 |
| [Mugu.SharpHMI.Operations](https://www.nuget.org/packages/Mugu.SharpHMI.Operations/1.0.0-preview.3) | 内存站与内置运算 | 随主包 |
| [Mugu.SharpHMI.Modbus](https://www.nuget.org/packages/Mugu.SharpHMI.Modbus/1.0.0-preview.3) | TCP、串口 RTU、RTU 透传 | 随主包 |
| [Mugu.SharpHMI.Input](https://www.nuget.org/packages/Mugu.SharpHMI.Input/1.0.0-preview.3) | 触屏输入与软键盘 | 随主包 |
| [Mugu.SharpHMI.Elements](https://www.nuget.org/packages/Mugu.SharpHMI.Elements/1.0.0-preview.3) | 控件、仪表与图表 | 随主包 |
| [Mugu.SharpHMI.S7](https://www.nuget.org/packages/Mugu.SharpHMI.S7/1.0.0-preview.3) | S7 Classic | 按需添加 |
| [Mugu.SharpHMI.Mitsubishi](https://www.nuget.org/packages/Mugu.SharpHMI.Mitsubishi/1.0.0-preview.3) | MC 与 SLMP | 两个入口共用此包 |
| [Mugu.SharpHMI.Fins](https://www.nuget.org/packages/Mugu.SharpHMI.Fins/1.0.0-preview.3) | FINS/UDP | 按需添加 |
| [Mugu.SharpHMI.TwinCatAds](https://www.nuget.org/packages/Mugu.SharpHMI.TwinCatAds/1.0.0-preview.3) | ADS 符号访问与通知 | 按需添加 |
| [Mugu.SharpHMI.OpcUa](https://www.nuget.org/packages/Mugu.SharpHMI.OpcUa/1.0.0-preview.3) | OPC UA 客户端 | 按需添加 |
| [Mugu.SharpHMI.Production.Abstractions](https://www.nuget.org/packages/Mugu.SharpHMI.Production.Abstractions/1.0.0-preview.3) | 身份、存储、设备提交契约 | 生产模块依赖 |
| [Mugu.SharpHMI.Production](https://www.nuget.org/packages/Mugu.SharpHMI.Production/1.0.0-preview.3) | 配方、账户、历史、审计服务 | 生产界面的依赖 |
| [Mugu.SharpHMI.Production.Wpf](https://www.nuget.org/packages/Mugu.SharpHMI.Production.Wpf/1.0.0-preview.3) | 生产会话和界面 | 使用生产面板时添加 |
| [Mugu.SharpHMI.Storage.Sqlite](https://www.nuget.org/packages/Mugu.SharpHMI.Storage.Sqlite/1.0.0-preview.3) | Windows 本地 SQLite 存储 | 使用 SQLite 时单独添加 |

## 3. 还原、发布并核对目录

仍在应用项目目录执行。选择一个新输出目录，避免旧驱动清单和数据混入。

~~~powershell
dotnet restore --source https://api.nuget.org/v3/index.json
dotnet list package --include-transitive --no-restore
dotnet publish -c Release --no-restore --self-contained false -o ./bin/publish-hmi
~~~

- 在依赖列表中核对所有 SharpHMI 包的版本。若使用企业 NuGet 镜像，确保它包含相同版本和全部传递依赖。运行机器不需要连接包源。
- 仅主包的应用可以没有 `HmiPlugins`。若加装 S7，发布目录内应出现 `HmiPlugins/Mugu.SharpHMI.S7.hmi.json`，同时应用能加载 `Mugu.SharpHMI.S7.dll` 及依赖。
- 整体复制发布目录，保留运行配置、依赖文件、运行时资源、清单与许可声明。上述框架依赖部署要求目标 Windows 具备匹配的 .NET 10 Desktop Runtime。
- 按[协议接入页](protocols.md)核对额外条件。ADS 的路由、OPC UA 的信任材料、串口驱动和设备参数由部署环境提供。

### 离线还原

NuGet 支持用目录作包源。若已有完整的 `feed` 目录，确认其中包含所用的 SharpHMI 包及第三方依赖。只有仓库时，先在联网的开发机上从仓库根目录运行 `pwsh -NoProfile -File scripts/SharpHMI/build-sharphmi.ps1 -Pack`，再复制生成的 `tests/.build/sharphmi/feed`。

将 `feed` 放在应用项目目录旁。在已添加 `PackageReference` 的应用目录执行以下命令，或把路径换成包源的绝对路径。已有应用的其他依赖也应在离线源内。

~~~powershell
dotnet restore --source ../feed
dotnet build -c Release --no-restore
~~~

只有 16 个 SharpHMI 产品包时，还需要第三方源。若产品包在 `../packages`，可联网使用 `dotnet restore --source ../packages --source https://api.nuget.org/v3/index.json`。命令行指定的源只对本次还原有效。

## 4. 在克隆的仓库里运行演示

本节只针对仓库自带的本机模拟端。应用使用者通过前面的 NuGet 命令安装即可。首次准备演示时，从仓库根目录运行，脚本会访问 NuGet.org 还原第三方依赖。

~~~powershell
pwsh -NoProfile -File scripts/SharpHMI/build-sharphmi.ps1
~~~

已准备好仓库离线依赖时，使用 `pwsh -NoProfile -File scripts/build.ps1`。两个程序可分别启动。

~~~powershell
./tests/.build/sharphmi/demo/Mugu.SharpHMI.TankDemo.exe
./tests/.build/sharphmi/protocol-demo/Mugu.SharpHMI.ProtocolDemo.exe
~~~

| 验证目标 | [分区脚本](../../scripts/SharpHMI/test-sharphmi.ps1) 的 `-Area` | 前置条件 |
| --- | --- | --- |
| 核心、地址与转换 | `Core`、`Protocols` | 对应工程依赖 |
| WPF、控件、生产模块 | `Wpf`、`Elements`、`Production` | Windows 桌面环境 |
| 单个协议 | `Modbus`、`S7`、`MelsecFins`、`TwinCatAds`、`OpcUa` | 仅运行需要的本机模拟分区 |
| 双罐、七站 | `Demo`、`ProtocolDemo` | 先发布示例，验证使用独立数据目录 |

例如只验证双罐可执行 `pwsh -NoProfile -File scripts/SharpHMI/test-sharphmi.ps1 -Area Demo -Offline`。维护者验证 NuGet 包交付时可使用 `scripts/build.ps1 -Pack -Consumer`，该模式会使用新缓存检查最小 WPF 工程和五个驱动包。

## 5. 升级与回退

1. 记录应用版本、完整包版本、点表与数据库版本，核对正在处理的写入及未决配方。
2. 关闭宿主，备份程序、配置和完整数据目录。不要让两个实例同时操作同一生产数据库。
3. 发布到新目录，先用内存或隔离环境复验登录、读数、权限和断线显示，再按现场流程核对实际点位。
4. 回退时恢复匹配的程序和数据。恢复数据库不会撤销已发送给设备的操作，未决结果仍要对照独立反馈检查。

---

[上一页 · 开发和加载驱动插件](plugins.md)　｜　[下一页 · 按症状排查问题](troubleshooting.md)
