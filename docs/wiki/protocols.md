# 协议选型与七站验证

[SharpHMI Wiki](README.md)　/　08

先确认对端真正提供的通信方式，再决定引用哪个驱动。品牌只能缩小选择范围。即使都使用 TCP，Modbus TCP、透明串口转发和 MC 二进制帧也有各自的配置。

## 根据设备资料选入口

| 已知条件 | `Driver` | 需要的模块 | 先拿到的信息 |
| --- | --- | --- | --- |
| 在进程内演练界面 | `Memory` | 随 WPF 引入 | 初始值、类型、单位 |
| 对端接收 Modbus TCP 帧 | `ModbusTcp` | 随 WPF 引入 | Host、Port、UnitId、区与偏移 |
| 串口或透明 RTU 网关 | `ModbusRtu` / `ModbusRtuOverTcp` | 随 WPF 引入 | 串口参数或 TCP 端点，以及站号 |
| 经典 S7 绝对地址 | `S7Classic` | `Mugu.SharpHMI.S7` | CPU、机架与槽号或 TSAP、DB 地址 |
| 三菱二进制 3E/4E | `McTcp` / `SlmpTcp` | `Mugu.SharpHMI.Mitsubishi` | 帧型、设备规格、路由、编号进制 |
| CS/CJ 兼容内存区 | `FinsUdp` | `Mugu.SharpHMI.Fins` | 本机地址、源和目标 FINS 节点 |
| TwinCAT PLC 符号 | `TwinCatAds` | `Mugu.SharpHMI.TwinCatAds` | AMS Net ID、运行时端口、路由、符号类型 |
| OPC UA 标量变量 | `OpcUa` | `Mugu.SharpHMI.OpcUa` | 端点、安全参数、信任关系、命名空间 URI、NodeId |

选定后继续阅读 [Modbus](modbus.md)、[S7 / MC / SLMP / FINS](plc.md) 或 [ADS / OPC UA](symbols.md)。按[NuGet 包清单](deployment.md)安装与主库同版本的驱动包。

## 用七站示例做一次对照

先按[部署页](deployment.md)生成两个示例，再运行以下文件。七站通过本机回环和测试路由通信。启动时会准备临时 UA 测试身份，发布目录需可写。

~~~powershell
./tests/.build/sharphmi/protocol-demo/Mugu.SharpHMI.ProtocolDemo.exe
~~~

| 试验 | 操作与预期 |
| --- | --- |
| 读数和单位 | A 罐 S7 读到 720，B 罐 FINS 读到 485，差值为 235，画面显示 23.5 个百分点 |
| 站内写入 | 选中一站，输入 85.5。预览为 `800 → 855`，取消不增加写计数，确认后检查回读和计数 |
| 主动通知 | 点“切换订阅值”。ADS 和 UA 液位分别变为 39.0% 与 68.0%，该操作不增加设备写入计数 |
| 会话隔离 | 先预览 B 站的改动，再断开并恢复 B 站。旧预览应无法提交，重新读取后再预览 |
| 跨站失效 | 触发 A 罐超限，再断开 B 站。依赖 B 的差值失效，其他六站仍可采集 |
| 部分完成 | 按[配方练习](recipes.md)让中间站丢应答，比较三个站点的回执 |

在“导出诊断”中查看 `data/diagnostics.json`，手工运行记录的是本次进程最近的命令结果。完整步骤和自动验证产物见[七站验收说明](../../examples/SharpHMI/ProtocolDemo/README.md)。

## 不要原样复制模拟端点

[App.xaml](../../examples/SharpHMI/ProtocolDemo/App.xaml) 里部分端口写成 0，ADS 和 UA 的声明也没有列出完整连接参数。示例的 [App.xaml.cs](../../examples/SharpHMI/ProtocolDemo/App.xaml.cs) 在主应用启动前调用 [Plant](../../examples/SharpHMI/ProtocolDemo/Plant.cs)，由本机模拟环境补齐这些值。独立应用必须配置实际端点和凭据来源。

- Modbus 使用 `Area`、`Offset`、`UnitId` 等字段。原生地址驱动使用 `Address` 和 `h:Option`。请勿把两种配置拼在同一个点上。
- S7、MC、SLMP 和 FINS 在设备上显式写出 `Host`、`Port`。ADS、UA 用协议自己的选项选择目标。即使某个通用字段有默认值，显式声明也可能触发校验。
- 设备先保持 `AllowWrites="False"`，点位保持 `ReadOnly`。先验证一个有已知值的点和一个变化的点，再扩展点表。检查重复地址和物理重叠，尤其是经不同别名或网关指向同一设备的情况。

## 记录一次接入的证据

| 项目 | 建议记录 |
| --- | --- |
| 设备 | 型号、固件、通信模块、驱动配置名、版本 |
| 映射 | 脱敏的逻辑键、地址格式、物理宽度、类型、单位、倍率、字序 |
| 数据 | 预期样本、实际样本、质量、样本年龄、原生状态 |
| 故障 | 断开哪一站、哪些值失效、其他站是否继续、恢复后代次是否更新 |
| 写入 | 仅对获准的测试区记录预览、请求号、计数、回执、独立反馈和未决处理 |

在记录中区分内存演练、回环服务端验证和实机验收。前两种结果不能直接推断某一型号、固件或工业网络已通过。

---

[上一页 · 输送线的权限、联锁与点动](operations.md)　｜　[下一页 · Modbus 地址与数据编码](modbus.md)
