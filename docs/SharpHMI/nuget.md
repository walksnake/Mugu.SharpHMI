# Mugu.SharpHMI

SharpHMI 是面向 .NET 10 WPF 应用的工业触屏类库。应用统一管理设备、点位与动作，页面通过 XAML 绑定数值、质量和命令结果。

## 安装

在目标为 `net10.0-windows` 且启用 `UseWPF` 的应用目录中安装基础包。使用同一版本的 SharpHMI 模块。

```powershell
dotnet add package Mugu.SharpHMI.Wpf --version 1.0.0-preview.3
```

在应用合并字典内注册 `HmiResources`，在窗口中声明 `xmlns:h="urn:mugu:sharphmi"`。可先用[纯 XAML 示例](https://github.com/walksnake/Mugu.SharpHMI/tree/main/examples/SharpHMI/QuickStart)中的内存设备练习读写。

## 按功能选包

| 功能 | NuGet 包 |
| --- | --- |
| 绑定、触屏、仪表、内存模拟与 Modbus | `Mugu.SharpHMI.Wpf` 自动引入 `Core`、`Abstractions`、`Input`、`Elements`、`Operations` 和 `Modbus` 模块 |
| 西门子 S7 经典通信 | `Mugu.SharpHMI.S7` |
| 三菱 MC 与 SLMP | `Mugu.SharpHMI.Mitsubishi` |
| 欧姆龙 FINS/UDP | `Mugu.SharpHMI.Fins` |
| TwinCAT ADS 与 OPC UA | `Mugu.SharpHMI.TwinCatAds`、`Mugu.SharpHMI.OpcUa` |
| 账户、配方、告警、审计 | `Mugu.SharpHMI.Production.Wpf` 引入 `Production` 和 `Production.Abstractions`，本机存储另装 `Mugu.SharpHMI.Storage.Sqlite` |

发布时保留依赖和 `HmiPlugins` 中的驱动清单。设备和点位默认只读。接入真实设备前需核对地址、权限和反馈，结果未知的写请求应先核实，避免重复发送。

[项目仓库](https://github.com/walksnake/Mugu.SharpHMI) · [开发与协议手册](https://github.com/walksnake/Mugu.SharpHMI/tree/main/docs/SharpHMI) · [Apache-2.0](https://github.com/walksnake/Mugu.SharpHMI/blob/main/LICENSE)
