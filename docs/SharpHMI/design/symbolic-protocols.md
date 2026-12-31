# TwinCAT ADS 与 OPC UA 接入及编码

[评审总览](index.md) · [寄存器与内存区协议](plc-frames.md) · [驱动契约及 XAML](driver-integration.md)

这两个驱动都需要维护设备会话和符号身份。以下列出适配层必须理解的编码、会话状态和测试边界。正式通信优先使用厂家或标准组织的 .NET 客户端。示例均为合成字节，未连接设备。

## 1. TwinCAT 3 ADS/AMS

### 连接模型

本方案将 TwinCAT 理解为从 Windows HMI 访问 TwinCAT 3 PLC Runtime 中发布的变量。选用 ADS 服务和 AMS 路由。EtherCAT 从站、NC 运动控制、PLC 启停和工程下载不在本批范围。

- 使用 [Beckhoff.TwinCAT.Ads](https://infosys.beckhoff.com/content/1033/tc3_ads.net/9407516427.html) 的 [AdsClient](https://infosys.beckhoff.com/content/1033/tc3_ads.net/9407517451.html)。建议第一版依赖现场已配置的兼容 ADS Router，应用不创建系统路由。未装 TwinCAT 的屏需另验独立 Router、分发许可、端口绑定与生命周期。针对所选 SDK 检查本机 Router 的最低版本。
- 目标地址由 6 个字节的 AMS Net ID 和 16 位 AMS Port 组成。第一 PLC 实例常用 851，其他实例须显式填写。路由由 Net ID 映射到远端主机，核对本机唯一身份和返回路径。TCP 48898 是普通 ADS 传输端口，不能传给 Connect 代替 851。[端口与帧结构](https://infosys.beckhoff.com/content/1033/tcadscommon/12440280843.html) · [PLC 实例端口示例](https://infosys.beckhoff.com/content/1033/te1410_tc3_interface_matlab/11512551819.html)
- 建立客户端后通过目标状态或实际读证明可达。在线和运行状态分别展示。若现场要求 [Secure ADS](https://infosys.beckhoff.com/content/1033/secure_ads/6798095243.html)，只通过已按要求配置并验证的路由接入，不自动改走明文。

### 报文解剖

以下为普通 ADS 数据帧。多字节整数用 LE。长度按字节计算。参考 [AMS 头字段与命令号](https://infosys.beckhoff.com/content/1033/tc3_ads_intro/115847307.html?id=7738940192708835096)、[Beckhoff 开源 ADS 实现](https://github.com/Beckhoff/ADS)和 [AdsBinaryReader](https://infosys.beckhoff.com/content/1031/tc3_adsnetref/7312722059.html?id=3700306432915230473)。

| 整包偏移 | 字段 | 规则 |
|---|---|---|
| 0–5 | AMS/TCP | 普通数据前两字节为 00 00，随后 UInt32 表示 32 字节 AMS 头加 ADS 数据长度 |
| 6–13 | Target | 6 字节目标 Net ID 加 UInt16 端口 |
| 14–21 | Source | 6 字节源 Net ID 加 UInt16 端口。应用侧本地端口通常由 Router 分配 |
| 22–25 | CommandId、StateFlags | 各 UInt16。普通 ADS 请求 0004H，响应 0005H，按标志位校验 |
| 26–37 | DataLength、ErrorCode、InvokeId | 各 UInt32。分别为 ADS 数据长度、AMS 级错误和请求标识 |
| 38 起 | ADS 数据 | 按命令解码。AMS 成功后还须检查 ADS Result，批量服务再检查每个子项 |

| 命令 | 请求负载 | 正常响应负载 |
|---|---|---|
| [Read 0002H](https://infosys.beckhoff.com/content/1033/tc3_ads_intro/115876875.html?id=4960931295000833536) | IndexGroup、IndexOffset、Length | Result、Length、Data |
| [Write 0003H](https://infosys.beckhoff.com/content/1033/tc3_ads_intro/115877899.html?id=8845698684103663373) | IndexGroup、IndexOffset、Length、Data | Result |
| [ReadWrite 0009H](https://infosys.beckhoff.com/content/1033/tcadscommon/12440300683.html) | IndexGroup、IndexOffset、ReadLength、WriteLength、Data | Result、Length、Data |
| 0006H、0007H、0008H | 注册通知、删除通知、设备主动通知 | 注册成功保存通知句柄。通知按会话和通知句柄分派，不能作为在途读写应答 |

上表中的固定负载字段均为 UInt32，Data 为变长字节。示例采用符号访问，用户只填写 `GVL.Tank.Level` 等已发布路径。

1. 查询符号类型、尺寸和读写许可，校验 WPF 点位声明。用 F003H 按名称取句柄，名称以零字节结尾，返回 UInt32。用 F005H 和句柄作为偏移读写，结束时用 F006H 释放句柄。通知句柄和变量句柄分别管理。[符号服务](https://infosys.beckhoff.com/content/1033/tcadscommon/12495372427.html)
2. 按稳定的符号类型访问 BOOL、INT、UINT、DINT、UDINT、REAL、LREAL。长度、符号和字节序按 PLC 声明核对。STRING 需核对字符编码和容量，WSTRING 另按宽字符布局，禁止猜测结构体填充或跨版本反序列化。首版开放标量，字符串先做限定长度的读。
3. 离散点批读可用 [Sum Read F080H](https://infosys.beckhoff.com/content/1031/tcadsnetref/12490098571.html)。ReadWrite 的 IndexOffset 为子项数，每项请求描述符 12 字节。先解析全部结果码，再按正常格式的各项预留长度定位，失败项不交付值。限制子项数量、总字节和单次耗时。F081H 批写仍有逐项结果，本批保持单点写。
4. [符号版本变化](https://infosys.beckhoff.com/content/1033/tc3_ads.net/9407907595.html)、无效句柄、Router 重连均触发代次更新，丢弃旧通知，重新读取类型并建句柄。恢复时先全量读，类型或长度变化的点保持无效。写入在途遇到异常时不自动重发。

### 向量 A1 和 A2

假设已获取测试句柄 1234H，读 UInt16，InvokeId 为 7。目标 1.2.3.4.1.1 的 AMS 端口 851，示例源 5.6.7.8.1.1 的端口为 30000。响应交换两端，返回值 1234H。每行一个完整的普通 ADS/TCP 数据帧。

~~~text
00 00 2C 00 00 00 01 02 03 04 01 01 53 03 05 06 07 08 01 01 30 75 02 00 04 00 0C 00 00 00 00 00 00 00 07 00 00 00 05 F0 00 00 34 12 00 00 02 00 00 00
00 00 2A 00 00 00 05 06 07 08 01 01 30 75 01 02 03 04 01 01 53 03 02 00 05 00 0A 00 00 00 00 00 00 00 07 00 00 00 00 00 00 00 02 00 00 00 34 12
~~~

A1 中 AMS/TCP 声明 44 字节，ADS 负载 12 字节。A2 分别为 42、10。若写入相同数值，Write 的负载为 `05 F0 00 00 34 12 00 00 02 00 00 00 34 12`。必须另分配 InvokeId。源端口、句柄全部是会话值，禁止存进 XAML。

## 2. OPC UA Client

### 会话、信任与节点

本批只接入 UA Client/Server 的 `opc.tcp`、UA Binary 和数据访问。独立配置端点 URL，端口从 URL 取。建议使用 OPC Foundation 的 [OPCFoundation.NetStandard.Opc.Ua.Client](https://github.com/OPCFoundation/UA-.NETStandard/blob/master/src/Opc.Ua.Client/NugetREADME.md)。排除 OPC DA、PubSub、历史访问、方法调用及原生 A&C 事件确认。现有 SharpHMI 告警仍由点位规则产生。

1. 获取端点，按配置匹配预期服务器身份、安全策略、消息模式和用户令牌类型。默认要求 SignAndEncrypt 和明确的安全策略。验证证书链、有效期、信任、主机名及应用身份。拒绝未知证书，无自动接受、无静默降级。应用证书、受信任列表和用户凭据由宿主统一管理，XAML 仅存引用名。[OPC UA 安全模型](https://reference.opcfoundation.org/specs/OPC-10000-2/4.10) · [Part 4 服务](https://reference.opcfoundation.org/specs/OPC-10000-4/full)
2. SDK 完成 Hello / Acknowledge、OpenSecureChannel、CreateSession、ActivateSession 和安全令牌续期。新会话读取 NamespaceArray。持久化命名空间 URI、标识类型和标识值，重新解析为本次索引。数字、字符串、Guid、ByteString 均为合法 NodeId 类型，首批验证数字和字符串。禁止仅以 DisplayName 或 BrowseName 直接猜 NodeId。[Part 3 节点模型](https://reference.opcfoundation.org/specs/OPC-10000-3/full)
3. 解析后检查 DataType、ValueRank、AccessLevel、UserAccessLevel，仅读写变量的 Value 属性（13）。首版限定标量 Bool、常用 16/32/64 位整数、Float、Double、String。Byte/SByte 需要显式的有界映射，数组、结构、ExtensionObject 阻止隐式写。按 OperationLimits 与协商消息容量拆分，请求过大时只允许重规划读操作。
4. 按全局 ServiceResult 和逐节点 StatusCode 两层判定。Bad 和 Uncertain 都保留原码且不参与正常运算。Good 带附加信息时识别溢出、语义变化等条件。写响应的 [Good_CompletesAsynchronously](https://reference.opcfoundation.org/specs/OPC-10000-4/5.11.4) 只能记为中间系统受理。写后独立 Read，maxAge=0 请求新读，检查来源、状态和时间。业务动作最终完成须依靠 PLC 反馈。
5. 建议先实现批量 Read，再开放 [Subscription](https://reference.opcfoundation.org/specs/OPC-10000-4/5.14) 和 [MonitoredItem](https://reference.opcfoundation.org/specs/OPC-10000-4/5.13)。记录服务器修订的发布间隔、采样间隔、队列长度与保活次数。校验通知序列，缺口先尝试 Republish，无法补齐时标明历史缺口并重新读基线。恢复会话时确认订阅仍有效，失败就重建。关闭时依次停止通知、释放订阅、会话和通道。

### 编码边界

| 层 | 编码与校验 |
|---|---|
| [UA TCP](https://reference.opcfoundation.org/specs/OPC-10000-6/7.1.2.2) | 消息类型 3 个 ASCII 字节、1 字节标志或保留值、UInt32 LE 消息长度。长度包含头。HEL、ACK 协商缓冲区、最大消息与分块能力 |
| [安全会话消息](https://reference.opcfoundation.org/specs/OPC-10000-6/6.7.2) | OPN、MSG、CLO 分别承载安全通道打开、普通消息、通道关闭。分块与最终块由 SDK 处理。SecureChannelId、令牌、SequenceNumber、RequestId 和服务的 RequestHandle 各有作用，不混用 |
| [内置数据](https://reference.opcfoundation.org/specs/OPC-10000-6/5.2.2) | 整数、IEEE 浮点按 LE。String 为 Int32 字节长度和 UTF-8 字节，−1 是空引用，0 是空串。DateTime 使用自 1601 年起的 100 ns 计数，保留缺失时间与 UTC 语义 |
| NodeId | 紧凑数字形式有 00、01、02 三类。03 为字符串，04 为 Guid，05 为 ByteString。区分普通 NodeId、ExpandedNodeId 和应用层持久化的 URI |
| [Variant](https://reference.opcfoundation.org/specs/OPC-10000-6/5.2.2.16) | 首字节低 6 位是[内置类型号](https://reference.opcfoundation.org/specs/OPC-10000-6/5.1.2)，bit 7 指示数组，bit 6 指示维度。不得把 UInt16 和 Int16 互换 |
| [DataValue](https://reference.opcfoundation.org/specs/OPC-10000-6/5.2.2.17) | 掩码 01、02、04、08、10、20 分别表示 Value、StatusCode、源时间、服务器时间、源附加精度、服务器附加精度。按规范字段顺序及 SDK 结果处理，未带状态字段时按默认 Good 解码，值缺失仍不得发布成零 |

### 向量 U1 至 U4

以下是独立的 UA Binary 字段片段，适合送入 SDK 编解码测试。完整安全消息还包含会话状态、序号、请求和安全字段，不能固定为一个通用网络报文。

~~~text
01 02 E9 03
03 02 00 05 00 00 00 4C 65 76 65 6C
01 05 34 12
03 00 00 00 E6 B6 B2
~~~

- U1 为本次命名空间索引 2、数值标识 1001 的 Four Byte NodeId。U2 为索引 2、字符串标识 Level。
- U3 为仅带 Value 的 DataValue，Variant 类型 UInt16，值 4660。U4 为单独的 UA String “液”，长度是 3 个 UTF-8 字节。
- 测试需额外覆盖相同 URI 从索引 2 变成 4、时间字段缺失、Bad/Uncertain、用户权限变化、订阅溢出、证书更新和会话重建。不能用一次连接成功推断写权限。
