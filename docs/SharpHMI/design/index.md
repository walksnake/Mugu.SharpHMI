# SharpHMI 多协议扩展设计

[驱动手册](../README.md) · [七站示例](../../../examples/SharpHMI/ProtocolDemo/README.md)

**五个按需引用的驱动包提供六个配置入口。** 本文介绍驱动的技术选型、接口与限制。具体实现见[协议插件](../../../src/SharpHMI/Plugins/)，回环验证范围见[集成测试](../../../tests/SharpHMI/IntegrationTests/)。

## 1. 审核范围

| 配置入口 | 首批交付目标 | 技术选择 | 明确的限制 |
|---|---|---|---|
| S7Classic | TCP 102、标准 DB、M、输入输出映像读取、专用通信区写入 | S7.NetPlus 适配，先完成互操作验证 | 不承诺优化 DB、S7commPlus、所有固件和受保护符号访问 |
| McTcp、SlmpTcp | 两种配置共用 TCP 二进制 3E / 4E 的连续字、位读写 | 自研一个 Mitsubishi 编解码器，按机型选择设备规格 | 首验 Q/L 兼容短规格，iQ-R 长规格单列。1E、ASCII、UDP、串口及 FX 特殊编号不纳入首验 |
| TwinCatAds | TwinCAT 3 PLC Runtime，按符号读写、批读、通知 | Beckhoff ADS .NET 客户端，依赖合适的 AMS Router 与路由 | 先验证已部署 Router 的 Windows。未安装 Router 的独立运行方案单列 |
| OpcUa | UA TCP、Binary、身份校验、按 NodeId 批读写、订阅 | OPC Foundation .NET 客户端 | 先做标量数据访问。PubSub、历史服务、方法、A&C 不纳入本批 |
| FinsUdp | CS/CJ 兼容 FINS/UDP，DM、CIO、WR、HR 及限定 AR 只读 | 自研内存区命令、节点路由与 SID 管理 | 目标系列和各区写权限逐机验证。FINS/TCP、Host Link 及 EM 扩展暂缓 |

**已确认的四个选择**

1. 同意将三菱 MC、SLMP 作为两个配置名，由一个插件实现共同的 QnA 兼容帧。设备系列与帧类型独立设置。[三菱手册中的兼容范围](https://dl.mitsubishielectric.com/dl/fa/document/manual/plc/sh080956eng/sh080956engn.pdf#page=10)
2. 同意将 TwinCAT 定义为 ADS/AMS 的 PLC 符号访问，首版依赖已配置的路由环境。[Beckhoff 运行条件](https://infosys.beckhoff.com/content/1033/tc3_ads.net/9407516427.html)
3. 同意 S7 首先接入经典绝对地址。设备若只允许优化 DB 或其他受保护访问，按设备现有开放能力另选接口。S7-1200/1500 的具体 CPU 和固件须列在验收表中。[西门子访问条件](https://docs.tia.siemens.cloud/r/simatic_s7_1200_manual_collection_enus_20/communication/s7-communication/get-and-put-read-and-write-from-a-remote-cpu?contentId=9F2fBTYvki2lr0gIBd7XMQ)
4. 同意保留旧驱动契约，新增逐点质量、会话代次、通知及主动回读，先交付轮询，再启用 ADS 通知和 OPC UA 订阅。各协议初始只读，写功能须按设备、点位和角色显式开放。

## 2. 详细设计

| 文档 | 审核重点 |
|---|---|
| [驱动集成与 XAML](driver-integration.md) | 同一 App.xaml 中声明 7 台设备，跨站计算和写入确认。配置冻结、可选接口、状态、采集、写入和配方 |
| [S7、MC / SLMP 与 FINS/UDP](plc-frames.md) | 连接过程、设备码、字节序、位地址、请求与响应、读写向量、异常处理 |
| [TwinCAT ADS 与 OPC UA](symbolic-protocols.md) | Net ID、符号句柄、ADS 命令、UA 安全会话、NodeId、DataValue、订阅及字段向量 |

与设备相关的约束分三级记录。厂商或标准明确的字段和行为可用于制定契约。S7 经典报文字段等开放实现资料用于互操作对照。硬件支持、吞吐和设备工程配置须以实机与确切固件验收为准。示例向量仅证明字段设计可复核。

## 3. 应用与插件边界

~~~text
App.xaml / HmiResources
    ├─ 设备、点位、计算、动作、生产服务
    └─ Composition → IDriverProvider → 每台设备的独立会话
                ↓
StationLoop → 逐点质量、代次、时效 → HmiEngine 快照
                ↓                         ↓
      WriteCoordinator             页面、配方、告警和历史
                ↓
        预览 → 确认 → 单次发送 → 独立核对
~~~

协议选型跟随设备。绑定 `Siemens.Level` 的页面无需知道 DB 号，也无需在切换窗口时创建连接。驱动按站、地址空间、单位和批量限额生成读计划。不同设备的读请求可并行，同站写入由现有站锁协调。批量采集不等于同一扫描时刻，跨设备计算明确要求样本有效期和最大时间差。

### 产品文件与改动

以下路径相对 [src/SharpHMI](../../../src/SharpHMI/)。新增文件名为设计建议。

| 文件或目录 | 改动 |
|---|---|
| Abstractions/Drivers.cs、DriverOptions.cs、DriverSamples.cs、WriteEvidence.cs | 保留现有 Provider 与 Driver，增加可序列化选项、详细采集与发送证据契约 |
| Abstractions/Points.cs、Core/HmiSettings.cs、PointValues.cs | 保持 Sample 旧构造，补充原生状态和时间。检查静态键、原生宽度和可写重叠，避免把 Modbus WordCount 用于所有字符串 |
| Core/StationLoop.cs、HmiEngine.cs、CalculationPlan.cs | 兼容旧值字典、接入新批次、会话代、质量和增量时效。保持单站隔离和跨站计算限制 |
| Core/WriteCoordinator.cs、WriteTicket.cs | 保留五种写结果，增加原生能力预检、发送阶段和新读核对。未知写入继续锁定 |
| Core/Composition.cs、Wpf/Declarations.cs、HmiResources.cs | 解析可选插件并显示缺少的驱动或依赖。新增 h:Option，设计器只检查配置 |
| Plugins/S7/、Plugins/Mitsubishi/、Plugins/Fins/ | 分别建立 S7 库适配、三菱帧与命令、FINS 数据报与路由。每包分离 Provider、地址、批读计划、传输和解码 |
| Plugins/TwinCatAds/、Plugins/OpcUa/ | 以内部客户端接口隔离第三方库。封装句柄、命名空间、订阅和重连，避免 SDK 对象进入 WPF 与生产服务 |
| SharpHMI.slnx、[构建脚本](../../../scripts/SharpHMI/build-sharphmi.ps1)、[分区测试脚本](../../../scripts/SharpHMI/test-sharphmi.ps1) | 按包登记工程并补齐离线依赖。新增测试分区，分别构建最小消费端与混合消费端 |

### 依赖与交付

- 建议按 `Mugu.SharpHMI.S7`、`.Mitsubishi`、`.Fins`、`.TwinCatAds`、`.OpcUa` 发包。插件引用 Abstractions 和自身依赖。保留 [WPF 内置清单](../../../src/SharpHMI/Wpf/builtins.json) 的现状，单独使用 Modbus 不需要安装新 SDK。
- 首选应用通过 NuGet 引用所需驱动包。包内 buildTransitive 目标在 build 和 publish 时生成各自 `HmiPlugins/*.hmi.json` 及驱动入口程序集。清单含唯一 Id、Contract=1、Assembly 和 Requires。依赖程序集须通过应用依赖图在默认上下文可解析，不能只复制一个 SDK 文件。保持[现有清单发现](../../../src/SharpHMI/Core/Composition.cs)入口，防止同一插件被文件流和宿主入口重复加载。手工投放应单独验证依赖解析，首版不承诺不同 SDK 版本共存。
- 新包发布前锁定经 net10.0-windows 验证的具体版本，复核签名、许可证、通知文件、传递依赖和离线源。商业现场还要核对 TwinCAT Router 的部署条件。
- 应用仅在启动时加载受信任插件。缺少插件、重复驱动、非法地址和相互冲突的写区在打开通信前给出确定性配置错误。远端断线、证书不受信、符号解析失败在运行时限制到相应设备或点位，其他站继续工作。

## 4. 实施次序与验收

| 阶段 | 交付 | 通过条件 |
|---|---|---|
| P0 契约和依赖试验 | 插件发现、强类型内部配置、质量与写入接口。先验证三个 SDK 的取消、依赖和重连 | 旧 Modbus XAML 与独立插件能运行。新旧驱动混用，JSON 往返无参数丢失。无新协议依赖的最小应用可发布 |
| P1 三菱与欧姆龙 | TCP 帧、UDP 数据报、命令与地址映射 | 独立模拟端验证 3E / 4E、短规格、奇数位、结束码、FINS 路由、SID 回绕和丢应答。长规格单独列结果 |
| P2 S7 | 绝对地址、协商、拆包和读写 | 通过不同协商 PDU 限额、单项错误、越界、位写独立性和受限 DB 拒绝测试。按 CPU 家族逐项登记 |
| P3 ADS 与 OPC UA 读写 | 符号和类型验证、证书、端点、批读、显式写后读 | ADS 句柄过期可恢复，UA 命名空间重排后仍命中同一节点。坏证书拒绝连接，错误身份无写权限，逐项质量隔离 |
| P4 通知及混合验收 | ADS 通知、UA 订阅、混合站双罐示例、离线包 | 旧会话迟到数据不能覆盖新值，保活不能使坏点恢复，掉线不影响其他站。跨站告警和配方能识别未知及部分成功 |

建议增加 `tests/SharpHMI/UnitTests/Protocols/` 进行地址、转换、时效、边界及模拟 SDK 测试，在 `IntegrationTests/` 按驱动分目录，`TestFixtures/` 放独立模拟端与厂商示例向量。模拟端不得调用被测编解码器生成预期答案。增加 `examples/SharpHMI/ProtocolDemo/`，沿用双罐操作场景，保留现有 TankDemo 的离线可运行性。

### 一次验收应能回答的问题

1. 同一应用中两站均定义 Level，A 值 720、B 值 485，原始差为 235。断开 B 后 A 继续刷新，差值无效，B 的高液位告警保持来源未知。B 恢复后按新样本重算。
2. 预览上限 85.5 后取消，设备发送数为 0。确认后只发送一次原始值 855。主动丢弃写应答后，未决锁在断线、重连及启用持久化后的应用重启中保持，不自动补写。
3. 验证负数、浮点、位号边界、双字次序和字符串容量。用 1234H、负数 −2、Float32 1.0 和跨字 11223344H 交叉检查，避免零值掩盖端序问题。
4. 更改 ADS 符号布局或 UA NamespaceIndex 后使旧预览失效，验证类型变化时禁止写入。模拟通知积压和序号缺口，确认告警记录缺口且时效可见。
5. 混合站配方只允许核实过的分项进入成功列表。不得以多条写响应推断全局事务完成。导出诊断含站点、驱动、代次、请求号、延时、质量、原码和写入阶段，不含秘密。
6. 每个通过的机型记录 CPU 或通信模块、固件、路由、工程配置、权限、类型、采样窗口、点数、实际批量、读写及断线结果。没有设备证据时标为模拟通过或待验。写入只在隔离验收站及指定测试区开展。

各协议可通过[分区测试脚本](../../../scripts/SharpHMI/test-sharphmi.ps1)分别验证。回环验证的结果仅适用于模拟环境，具体机型和固件仍需单独验收。
