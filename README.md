# Mugu.SharpHMI

**用 XAML 为多台 PLC 构建 Windows 触屏界面。** SharpHMI 是面向 .NET 10 的 WPF 人机界面（HMI）类库。你在应用里集中定义设备、点位和操作，页面按点名绑定数据。切换页面时，各站继续采集，窗口和导航由你的 WPF 应用管理。

[快速开始](#快速开始) · [中文 Wiki](docs/wiki/README.md) · [示例](#选择示例) · [协议与驱动](#协议与驱动) · [开发手册](docs/SharpHMI/README.md) · [Apache-2.0](LICENSE)

![双罐示例中 A 罐液位为 72%，B 罐为 48.5%，右侧可预览并写入液位上限](docs/ui/sharphmi/tank-demo.png)

[双罐示例](examples/SharpHMI/README.md)运行截图。两个 Modbus TCP 从站都在本机。你可以断开 B 站，观察 A 罐继续刷新、两罐液位差失效，再恢复连接。

## 快速开始

在 **Windows、.NET 10 WPF** 应用的 `.csproj` 所在目录，从 NuGet.org 安装 [Mugu.SharpHMI.Wpf](https://www.nuget.org/packages/Mugu.SharpHMI.Wpf/1.0.0-preview.3)。主包已包含内存模拟、Modbus 和触屏控件所需的依赖。

```powershell
dotnet add package Mugu.SharpHMI.Wpf --version 1.0.0-preview.3 --source https://api.nuget.org/v3/index.json
```

应用应使用 `net10.0-windows` 和 `UseWPF=true`。没有现成工程时，按 [Wiki 的三个完整文件](docs/wiki/project.md)创建应用，或运行下面的 [QuickStart](examples/SharpHMI/QuickStart/)。示例使用内存设备，无需 PLC、串口或数据库。

从仓库运行示例时，使用 PowerShell 7 和符合 [global.json](global.json) 的 SDK，基准版本为 `10.0.301`。下面显式指定 NuGet.org 并启用 QuickStart 的包模式。断网环境可使用[本地 NuGet 源](docs/wiki/deployment.md#离线还原)。

```powershell
git clone https://github.com/walksnake/Mugu.SharpHMI.git
Set-Location Mugu.SharpHMI
dotnet restore examples/SharpHMI/QuickStart -p:UseHmiPackage=true --source https://api.nuget.org/v3/index.json --packages ./tests/.build/sharphmi/packages
dotnet run --project examples/SharpHMI/QuickStart -c Release --no-restore -p:UseHmiPackage=true
```

窗口打开后，模拟罐的液位应为 **48.5%**。输入 `60`，点“预览并写入”，确认框会显示原始值 `485 → 600`。取消后液位保持不变，重新提交并确认后液位变为 **60%**。

### 从点位到界面

[App.xaml](examples/SharpHMI/QuickStart/App.xaml) 把 `Tank` 设为默认设备。`Level` 以 0.1 个百分点为单位存储，读取时除以 10，写入时乘以 10。以下是资源字典中的计算和动作声明。

```xml
<h:HmiResources.Calculations>
    <h:ComputedTag Id="Percent" Function="Divide" Args="Level,10"/>
</h:HmiResources.Calculations>
<h:HmiResources.Actions>
    <h:PointAction Id="SetLevel" Target="Level" Function="Multiply" Args="$input,10"/>
</h:HmiResources.Actions>
```

[MainWindow.xaml](examples/SharpHMI/QuickStart/MainWindow.xaml) 声明 `xmlns:h="urn:mugu:sharphmi"` 后，普通 WPF 控件就能显示计算值、调出数字键盘并提交操作。

```xml
<TextBlock Text="{h:Read Calc.Percent}" FontSize="40"/>
<ProgressBar Height="24" Maximum="100" Value="{h:Read Calc.Percent, Field=Value}" Margin="0,12"/>
<TextBox Name="Draft" h:Keyboard.Layout="Decimal" Height="50" VerticalContentAlignment="Center"/>
<Button Height="56" Content="预览并写入" Margin="0,16" Command="{h:Invoke SetLevel}"
        CommandParameter="{Binding ElementName=Draft, Path=Text}"/>
<TextBlock Text="{h:WriteResult Level}"/>
```

## 选择示例

| 想尝试的功能 | 示例入口 | 运行方式 |
| --- | --- | --- |
| 纯 XAML 绑定、数值换算和写入确认 | [QuickStart](examples/SharpHMI/QuickStart/) | 单个内存设备 |
| 速度编辑、联锁、模式选择、点动和实时告警 | [PointDemo 输送线](examples/SharpHMI/PointDemo/Panel.xaml) | 内存设备，首次创建本机管理员 |
| 趋势、触屏输入、中英文切换、配方、告警和审计 | [TankDemo 双罐](examples/SharpHMI/README.md) | 两个本机 Modbus TCP 从站 |
| 跨协议计算、订阅、断线与写入结果核对 | [ProtocolDemo 七站](examples/SharpHMI/ProtocolDemo/README.md) | 七个本机回环站 |

### 运行双罐和七站示例

以下命令均在仓库根目录执行。首次为这两个示例准备依赖时，[构建脚本](scripts/SharpHMI/build-sharphmi.ps1)会从 NuGet.org 还原第三方依赖并生成本地包源。仅运行过 QuickStart 时，其他驱动的依赖仍需准备。

```powershell
pwsh -NoProfile -File scripts/SharpHMI/build-sharphmi.ps1
./tests/.build/sharphmi/demo/Mugu.SharpHMI.TankDemo.exe
```

七站示例的启动命令为 `./tests/.build/sharphmi/protocol-demo/Mugu.SharpHMI.ProtocolDemo.exe`。两个示例的演示账户只用于本机测试，发布目录需可写。

## 协议与驱动

内存和 Modbus 驱动随主库引入，其他协议安装同版本 NuGet 包。详见 [16 个包的用途与安装方法](docs/wiki/deployment.md)。

| 设备或协议 | XAML 中的 `Driver` | 所需模块 |
| --- | --- | --- |
| [内存模拟](examples/SharpHMI/QuickStart/App.xaml) | `Memory` | 内置 |
| [Modbus TCP、串口 RTU、RTU 透传](docs/SharpHMI/reference/sharphmi-modbus.md) | `ModbusTcp`、`ModbusRtu`、`ModbusRtuOverTcp` | 内置 |
| [西门子 S7 经典绝对地址](docs/SharpHMI/reference/s7.md) | `S7Classic` | `Mugu.SharpHMI.S7` |
| [三菱 MC / SLMP 二进制 3E、4E 帧](docs/SharpHMI/reference/melsec-fins.md) | `McTcp`、`SlmpTcp` | `Mugu.SharpHMI.Mitsubishi` |
| [欧姆龙 FINS/UDP](docs/SharpHMI/reference/melsec-fins.md) | `FinsUdp` | `Mugu.SharpHMI.Fins` |
| [TwinCAT ADS 符号与通知](docs/SharpHMI/reference/twincat-ads.md) | `TwinCatAds` | `Mugu.SharpHMI.TwinCatAds` |
| [OPC UA 标量读写与订阅](docs/SharpHMI/reference/opcua.md) | `OpcUa` | `Mugu.SharpHMI.OpcUa` |

接入实际设备前，请按机型、固件、路由和点表验证通信。设备和点位默认只读。发送后若应答丢失，框架会锁定结果未知的目标，需核实后再操作。详见[点位读写与核对](docs/SharpHMI/reference/sharphmi.md)。

## 构建与贡献

准备好完整的本地包源后，可离线构建[解决方案](src/SharpHMI/SharpHMI.slnx)、生成本地 NuGet 包，或单独运行核心测试。按需选择以下命令。

```powershell
dotnet build src/SharpHMI/SharpHMI.slnx -c Release
pwsh -NoProfile -File scripts/build.ps1 -Pack
pwsh -NoProfile -File scripts/SharpHMI/test-sharphmi.ps1 -Area Core -Offline
```

- **接入项目**　从 [NuGet 安装与部署](docs/wiki/deployment.md)选择需要的包。[控件与触屏](docs/SharpHMI/reference/sharphmi-elements.md)、[点位操作](docs/SharpHMI/reference/point-actions.md)和[生产管理](docs/SharpHMI/reference/sharphmi-production.md)提供更多用法。
- **扩展协议**　实现 [`IDriverProvider` 和 `IPointDriver`](src/SharpHMI/Abstractions/Drivers.cs)，通过 `HmiPlugins/*.hmi.json` 清单加载。可参考[独立测试插件](tests/SharpHMI/PluginTests/TestPlugin/)。
- **报告问题或提交改动**　报告问题时附上复现步骤、运行环境和脱敏后的点位配置。提交改动时说明影响范围和定向测试结果。界面改动建议附上前后截图。

## 许可证

本项目采用 [Apache License 2.0](LICENSE)。第三方依赖各自的许可声明随对应模块保留。
