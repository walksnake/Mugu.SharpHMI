# SharpHMI 触屏类库

SharpHMI 是供 .NET 10 WPF 应用引用的类库。应用负责窗口、导航和启动关闭。首次使用请先按[快速开始](../../README.md#快速开始)还原依赖并运行内存示例。

| 任务 | 文档与实现 |
|---|---|
| 创建应用、切换语言 | [类库手册](reference/sharphmi.md) · [纯 XAML 入门](../../examples/SharpHMI/QuickStart/App.xaml) |
| 定义多台 PLC 和点位 | [通用 Modbus 地址、编码与写入](reference/sharphmi-modbus.md) · [双罐应用资源](../../examples/SharpHMI/TankDemo/App.xaml) |
| 配置受管动作、数字键盘与实时告警 | [声明式点位操作](reference/point-actions.md) · [输送线示例](../../examples/SharpHMI/PointDemo/Panel.xaml) |
| 复用 WPF 原生控件和图形 | [触屏输入、控件与趋势](reference/sharphmi-elements.md) |
| 发布配方、确认告警、查询历史与审计 | [生产管理手册](reference/sharphmi-production.md) |
| 验证交互及故障处理 | [九页双罐验收步骤](../../examples/SharpHMI/README.md) · [分区测试脚本](../../scripts/SharpHMI/test-sharphmi.ps1) |

应用级资源统一管理连接和生产服务，页面通过绑定访问点位。默认数字键盘优先显示在输入框下方，下方空间不足时向上展开。双罐示例使用两台本机 Modbus TCP 模拟从站，现场串口、网关和实际 PLC 需要分别验证。

## 多协议接入

[七站综合验收](../../examples/SharpHMI/ProtocolDemo/README.md) · [全局 XAML](../../examples/SharpHMI/ProtocolDemo/App.xaml) · [多协议扩展设计](design/index.md)

| 配置名 | 按需引用的包 | 使用说明 |
|---|---|---|
| S7Classic | Mugu.SharpHMI.S7 | [经典 S7](reference/s7.md) |
| McTcp、SlmpTcp | Mugu.SharpHMI.Mitsubishi | [TCP 二进制 3E / 4E](reference/melsec-fins.md) |
| FinsUdp | Mugu.SharpHMI.Fins | [欧姆龙 CS/CJ](reference/melsec-fins.md) |
| TwinCatAds | Mugu.SharpHMI.TwinCatAds | [符号与通知](reference/twincat-ads.md) |
| OpcUa | Mugu.SharpHMI.OpcUa | [安全端点与订阅](reference/opcua.md) |

从 NuGet.org 安装 [Mugu.SharpHMI.Wpf](https://www.nuget.org/packages/Mugu.SharpHMI.Wpf/1.0.0-preview.3) 和所需驱动，版本统一为 `1.0.0-preview.3`。完整清单见[安装与部署](../wiki/deployment.md)。[第三方互操作测试脚本](../../scripts/SharpHMI/test-protocol-crosscheck.ps1)提供独立复验入口。硬件型号、固件和现场路由需分别验收。

[解决方案](../../src/SharpHMI/SharpHMI.slnx) · [总索引](../README.md) · [双罐界面](../ui/sharphmi/tank-demo.png)
