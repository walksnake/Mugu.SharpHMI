# SharpHMI 使用与开发 Wiki

[仓库首页](../../README.md)　·　[类库与驱动参考](../SharpHMI/README.md)　·　[示例源代码](../../examples/SharpHMI/)　·　[解决方案](../../src/SharpHMI/SharpHMI.slnx)

SharpHMI 把设备通信接入现有的 .NET 10 WPF 应用。你在应用级定义设备、点位和动作，窗口用 XAML 显示值、接收输入、提交操作。本指南从一只模拟罐开始，逐步引入双罐、输送线和七站示例。入门练习只需一台 Windows 开发机。

本指南统一使用 [Mugu.SharpHMI.Wpf 1.0.0-preview.3](https://www.nuget.org/packages/Mugu.SharpHMI.Wpf/1.0.0-preview.3) 及同版本 NuGet 包。可以直接[新建工程](project.md)，也可以从仓库[运行 QuickStart](quickstart.md)。断网环境见[离线还原](deployment.md#离线还原)。

![双罐应用显示两台站点的连接状态、液位、差值和待提交上限](../ui/sharphmi/tank-demo.png)

图中 B 罐输入框里的 **85.5** 是草稿，下方的 **80** 才是当时读到的上限。理解这两个值为何可以不同，是排查“输入完成了，设备怎么没变”的第一步。

## 从你的任务开始

| 我想做什么 | 建议阅读顺序 | 可以用什么判断完成 |
| --- | --- | --- |
| 第一次接触类库 | [运行示例](quickstart.md) → [新建工程](project.md) | 自己的窗口能把 48.5% 改为 60%，取消时不改变读数 |
| 接入多台设备 | [数据质量](points.md) → [选型](protocols.md) → 对应驱动页 | 断开一站，其他站继续刷新，依赖值显示失效 |
| 设计操作画面 | [触屏与图表](controls.md) → [输送线](operations.md) → [写入](writes.md) | 开关、点动、编辑和命令结果都有独立反馈 |
| 实施生产管理 | [账户与告警](production.md) → [配方](recipes.md) | 分辨消音、确认、恢复，并能核对一次部分成功的下发 |
| 安装或扩展驱动 | [NuGet 包清单](deployment.md) → [宿主生命周期](architecture.md) → [插件](plugins.md) | 目标机器能加载所需驱动，缺依赖时能定位到文件 |
| 处理现场报告 | [按症状排障](troubleshooting.md) → [写入回执](writes.md) | 能说明请求是否发出、是否有应答、还有什么待核实 |

## 完整目录

| 篇章 | 章节 |
| --- | --- |
| 环境和工程 | 01 [第一次运行与写入确认](quickstart.md) · 02 [从空目录创建 WPF 工程](project.md) |
| 运行机制 | 03 [应用启动、采集与关闭](architecture.md) · 04 [点位、计算与数据质量](points.md) · 05 [写入回执与丢应答处理](writes.md) |
| 界面开发 | 06 [触屏、图表与多语言](controls.md) · 07 [输送线的权限、联锁与点动](operations.md) |
| 设备接入 | 08 [协议选型与七站验证](protocols.md) · 09 [Modbus 地址与数据编码](modbus.md) · 10 [S7、MC、SLMP 与 FINS](plc.md) · 11 [TwinCAT ADS 与 OPC UA](symbols.md) |
| 生产功能 | 12 [账户、告警与历史记录](production.md) · 13 [配方发布、下发与核对](recipes.md) |
| 扩展和维护 | 14 [开发和加载驱动插件](plugins.md) · 15 [NuGet 安装与部署检查](deployment.md) · 16 [按症状排查问题](troubleshooting.md) |

## 读示例前先认清几个名字

| 术语 | 在示例中的含义 |
| --- | --- |
| 站点、设备 | 一组连接与点表，如 `PLC_B`。设备标识在应用内唯一 |
| 点位、地址 | `PLC_B.HighLimit` 是应用使用的逻辑键，保持寄存器偏移 40 是驱动使用的物理位置 |
| 原始值、工程值 | 设备中的 `855` 经换算显示为 `85.5%`。两个数的单位不同 |
| 计算点 | `Calc.Delta` 由其他点计算得到，没有可直接写入的设备地址 |
| 质量、时效 | 数值是否可信、样本距离现在多久。在线的设备也会有单个坏点 |
| 动作、票据、回执 | 动作定义写什么，票据保存本次预览，回执记录提交后能确认到哪一步 |
| 回环站 | 示例在本机启动的协议模拟端，通过本机网络收发报文。`Memory` 则直接在进程内保存值 |

## 使用约定

- 安装命令在应用工程目录执行，仓库示例和验证脚本从仓库根目录使用 PowerShell 7 执行。
- [独立工程](project.md)给出三个完整文件。其他页面会注明节选放置位置，XAML 前缀 `h` 统一指向 `urn:mugu:sharphmi`。
- 本文按仓库内的实现和构建脚本编写。驱动可配置范围见[协议参考](../SharpHMI/README.md)，真实控制器、固件、权限和路由需逐项验证。文中写入练习仅用于指定的本地示例。
