# SharpHMI 文档

[仓库首页](../README.md) · [中文 Wiki](wiki/README.md) · [NuGet 安装与部署](wiki/deployment.md) · [类库与驱动手册](SharpHMI/README.md) · [解决方案](../src/SharpHMI/SharpHMI.slnx)

初次使用请从[第一个 WPF 工程](wiki/project.md)开始。需要处理断线或核对写入结果时，可直接查阅[故障排查](wiki/troubleshooting.md)。

## 运行示例

| 目标 | 入口 |
| --- | --- |
| 用纯 XAML 读写液位 | [快速开始](../README.md#快速开始) · [设备和点位](../examples/SharpHMI/QuickStart/App.xaml) · [窗口绑定](../examples/SharpHMI/QuickStart/MainWindow.xaml) |
| 在输送线上配置权限、联锁和点动 | [点位操作](SharpHMI/reference/point-actions.md) · [页面代码](../examples/SharpHMI/PointDemo/Panel.xaml) |
| 验证告警、配方和断线恢复 | [双罐操作步骤](../examples/SharpHMI/README.md) · [界面截图](ui/sharphmi/tank-demo.png) |
| 接入不同协议的设备 | [七站操作步骤](../examples/SharpHMI/ProtocolDemo/README.md) · [多站点表](../examples/SharpHMI/ProtocolDemo/App.xaml) |

## 开发应用

- [类库使用手册](SharpHMI/reference/sharphmi.md)介绍依赖、离线打包、XAML 绑定、写入结果核对及自定义插件。
- [触屏输入和专用控件](SharpHMI/reference/sharphmi-elements.md)涵盖键盘、仪表、图形与趋势。
- [生产管理](SharpHMI/reference/sharphmi-production.md)介绍用户权限、配方、告警、历史和审计。
- [多协议设计](SharpHMI/design/index.md)说明驱动契约、报文和各协议的适用范围。
- [构建与贡献](../README.md#构建与贡献)介绍本地构建和提交要求。使用[分区测试脚本](../scripts/SharpHMI/test-sharphmi.ps1)验证受影响的模块。
