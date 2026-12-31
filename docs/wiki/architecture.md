# 应用启动、采集与关闭

[SharpHMI Wiki](README.md)　/　03

假设总览和趋势页都要读 `PLC_B.Level`。把站点配置放在应用级，两个页面就能共享同一次采集。切页只改变谁在显示数据，设备会话由应用管理。

## 沿一条数据流理解分层

~~~mermaid
flowchart LR
    A["App.xaml 设备与动作"] --> B["HmiResources 组装服务"]
    B --> C["每站驱动与 StationLoop"]
    C --> D["HmiEngine 采样快照"]
    D --> E["计算点与质量"]
    E --> F["WPF 绑定"]
    E --> G["告警、历史与配方"]
    F --> H["预览与确认"]
    H --> I["写入协调与独立回读"]
    I --> C
~~~

| 层 | 负责的工作 | 读源码时从这里进入 |
| --- | --- | --- |
| 应用 | 窗口导航、设备参数、主题、启动前准备 | [双罐 App.xaml.cs](../../examples/SharpHMI/TankDemo/App.xaml.cs) |
| 资源 | 发现插件、连接应用事件、挂接 UI 与输入 | [HmiResources](../../src/SharpHMI/Wpf/HmiResources.cs) |
| 核心 | 冻结配置、协调每站采集、计算和写入 | [HmiEngine](../../src/SharpHMI/Core/HmiEngine.cs) · [StationLoop](../../src/SharpHMI/Core/StationLoop.cs) |
| 驱动 | 解析地址、组织协议报文、维护会话 | [契约](../../src/SharpHMI/Abstractions/Drivers.cs) · [实现](../../src/SharpHMI/Plugins/) |
| 界面 | 绑定快照、提交命令、更新语言、显示结果 | [绑定](../../src/SharpHMI/Wpf/Bindings.cs) · [视图值](../../src/SharpHMI/Wpf/ViewRegistry.cs) |
| 可选生产模块 | 身份与授权、告警、配方、历史与审计 | [ProductionResources](../../src/SharpHMI/Production.Wpf/ProductionResources.cs) |

## 应用启动时发生什么

1. `App.xaml` 解析 `Application.Resources`。把 `HmiResources` 放在应用的 `ResourceDictionary.MergedDictionaries` 中。需要生产模块时在其后声明 `ProductionResources`，后者构造时就要访问前者。
2. 如需动态组装设备，在自己的 `OnStartup` 中先设置参数，再调用 `base.OnStartup(e)`。双罐宿主在这里替换动态端口，输送线在这里注册动作和角色。不要等窗口的 `Loaded` 事件再补点表。
3. 应用启动事件触发 [Composition](../../src/SharpHMI/Core/Composition.cs)。系统读取[内置清单](../../src/SharpHMI/Wpf/builtins.json)，发现 `HmiPlugins`，执行宿主的 `Configure` 和模块注册，再创建引擎。此时会检查配置、依赖与驱动匹配。
4. 资源层初始化视图、语言资源和键盘，触发 `EngineReady`，然后启动采集。此事件表示引擎可用，第一批样本可能尚未到达。首屏应容许“尚未采样”。
5. 设计器会跳过实际采集。若设计器能打开而运行时失败，先查插件和配置，再查设备链路。

## 选择一种配置方法

**固定点表**适合在 [App.xaml](../../examples/SharpHMI/TankDemo/App.xaml) 中声明 `Devices`、`Calculations` 和 `Actions`。所有页面使用逻辑键，替换地址时优先修改这里。

**程序生成点表**适合操作类型、权限和联锁要一起登记的工程。参考 [PointDemo](../../examples/SharpHMI/PointDemo/App.xaml.cs)，先配置 `Catalog`，再用 `Install` 把站点装入宿主。不要同时用 XAML 再定义同名设备。

**扩展服务**使用 `HmiResources.Current.Configure` 挂接依赖注入。协议扩展走[插件契约](plugins.md)。启用生产模块后，它会登记自己的写入策略，再登记另一份 `IWritePolicy` 会导致启动失败。

## 采集、显示与存储的时间不同

- 每站独立调度，采集和发送由同一站的锁协调。共享串口的站还要等待物理通道。轮询间隔描述调度参数，不能据此假定两站样本同时到达。
- [计算计划](../../src/SharpHMI/Core/CalculationPlan.cs) 按依赖顺序处理计算点。某一站失效时，依赖它的分支会失效，其他独立分支可以继续工作。
- `HmiEngine.Changed` 的回调可能来自后台。优先通过绑定更新控件。自定义页面需要 UI 刷新时，可参考 `HmiResources.Refreshed`，在页面卸载时解除订阅。
- 生产模块把完整快照与连接状态一起送入有序队列。历史保存间隔由生产选项控制。趋势图的重绘频率、历史采样间隔、站点轮询周期各自独立。

## 关闭与复验

WPF 应用退出时，资源层停止视图更新、拆除软键盘、释放引擎及驱动，再通知模块结束并释放容器。自行持有的模拟站、计时器和事件订阅仍由宿主清理。

在双罐示例启动“自动循环”，切到告警页再回到趋势页。检查历史是否继续增长。随后只断开 B 站，比较 A、B 和差值的显示。这个练习可以区分页面自身刷新、站点连接和跨站计算三种行为。

---

[上一页 · 从空目录创建 WPF 工程](project.md)　｜　[下一页 · 点位、计算与数据质量](points.md)
