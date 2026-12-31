# S7、MC / SLMP、FINS/UDP 报文设计

[评审总览](index.md) · [ADS 与 OPC UA](symbolic-protocols.md) · [驱动契约及 XAML](driver-integration.md)

以下为 SharpHMI 客户端拟实现的读写子集。十六进制向量是合成的编解码测试输入，按字段自行构造。换行只表示字段分组。示例中的站号、路由、设备类型和地址均为测试设定。BE 表示高字节在前，LE 表示低字节在前。

## 1. Siemens S7

### 连接和机型边界

采用经典 S7comm 变量访问。S7-300/400 先核对以太网接口或通信处理器、连接资源和 TSAP。S7-1200/1500 仅将明确允许相应访问、具有绝对地址的标准 DB 列为候选。需要设备方确认 CPU、固件、保护配置和通信区。优化 DB、S7commPlus、受保护的符号化访问不在本批范围。若目标已有获授权的 OPC UA 端点，可另行配置 OPC UA 驱动。HMI 不修改 PLC 安全配置，不自动切换访问方式。[Siemens S7-1200 访问条件](https://docs.tia.siemens.cloud/r/simatic_s7_1200_manual_collection_enus_20/communication/s7-communication/get-and-put-read-and-write-from-a-remote-cpu?contentId=9F2fBTYvki2lr0gIBd7XMQ) · [S7-1500 通信手册](https://docs.tia.siemens.cloud/r/simatic_s7_1500_et_200mp_manual_collection_enus_20/comprehensive-information/communication-function-manuals/communication/s7-communication/s7-communication)

1. TCP 102 → RFC 1006 TPKT → COTP CR/CC → S7 Setup Communication（F0）→ Read Var（04）与 Write Var（05）。常见目标 TSAP 的高字节表示连接类别，低字节为 `(rack << 5) | slot`。显式 LocalTsap、RemoteTsap 成对使用，与按机架推导互斥。机架和槽位必须按工程填写。
2. TPKT 的 03、00 后跟 BE16 整包长度，包含自身 4 字节。COTP 先按长度和 EOT 处理，常见完整数据段为 `02 F0 80`。S7 协商 PDU 限额从 32 开始计，不含 TPKT 和 COTP。读取按请求和预期应答两个方向的上限分包，初版每连接一笔在途。
3. 必须核对应用引用号、功能、项目数、长度、全局错误和逐项返回值。连接重建后重新协商。经典协议字段以 [RFC 1006](https://www.rfc-editor.org/rfc/rfc1006.html)、[Wireshark 连接说明](https://wiki.wireshark.org/S7comm)、[Apache PLC4X 协议描述](https://github.com/apache/plc4x/blob/develop/protocols/s7/src/main/resources/protocols/s7/s7.mspec)及 [python-snap7 实现](https://python-snap7.readthedocs.io/en/stable/_modules/snap7/s7protocol.html)交叉核对。后两项作为互操作参考，不代表 Siemens 对全部机型的承诺。

### 地址与编码

| 点位 | 解释 | 拟支持类型 |
|---|---|---|
| DB1.DBX2.3 | DB 1，第 2 字节的 bit 3，位地址为 19 | Bool |
| DB1.DBB2、DB1.DBW2、DB1.DBD4 | 偏移始终以字节计。DBW2 占 2、3 两字节 | 字节只读扩宽到 UInt16，字和双字按声明解释为整数或 Float32 |
| M10.0、MW10、MD12 | 标志区。非 DB 地址的 DB 编号为 0 | Bool、16 / 32 位整数、Float32 |
| I0.0、Q0.0 | 输入、输出映像 | 本批只读。写入通过专用 DB 或获准的 M 点 |
| DB1.DBB20 配合 String 和显式容量 | 标准 STRING 首字节为最大长度，其次为当前长度，再跟单字节字符数据 | 先支持只读，验证当前长度不超过容量和实收字节数。WSTRING 另行适配 |

逻辑类型与存储宽度不匹配时启动失败。整数和 REAL 采用高字节在前。BOOL 读取可从已读取字节中按最低位为 0 提取。写单个位须使用原生位访问。若所选库用整字节读改写，则关闭该路径。字符串类型由[西门子 STRING 布局](https://docs.tia.siemens.cloud/r/simatic_s7_1200_manual_collection_enus_20/extended-instructions/string-and-character/string-data-overview)约束。区域编号参照 [S7 数据类型定义](https://python-snap7.readthedocs.io/en/3.5.0/_modules/snap7/datatypes.html)。

| 字段 | 编码要点 |
|---|---|
| S7 Job 头 | 32、01、保留 2 字节、PDU 引用 BE16、参数长 BE16、数据长 BE16。Ack_Data 的类型为 03，另有错误类和错误码各 1 字节 |
| 参数 | 功能、项数各 1 字节。每个 S7ANY 为 `12 0A 10`、元素类型、数量 BE16、DB 号 BE16、区域、位地址 BE24。区域 81 / 82 / 83 / 84 对应 I / Q / M / DB。按目标和库范围限制有效地址，越界不得截断 |
| 长度 | 本方案以 BYTE（02）为单位读写连续字节，单个位用 BIT（01）。参数的元素类型与数据段传输类型分开解释。数据段 04 的长度按位计，03 的单个位长度为 1 |
| 数据 | 读回每项含返回码、传输类型、长度和数据。成功 FF。多项读的奇数字节负载在后续项前处理填充，填充不计入本项有效长度。写请求项首字节为 00，写响应逐项检查返回码 |

### 测试向量 S1 至 S4

读取 DB1.DBW2，按 2 个 BYTE 编址，引用号 1。预期 UInt16 为 4660。写入向量使用同一地址和数值，引用号 2。每行一个完整 TPKT。

~~~text
03 00 00 1F 02 F0 80 32 01 00 00 00 01 00 0E 00 00 04 01 12 0A 10 02 00 02 00 01 84 00 00 10
03 00 00 1B 02 F0 80 32 03 00 00 00 01 00 02 00 06 00 00 04 01 FF 04 00 10 12 34
03 00 00 25 02 F0 80 32 01 00 00 00 02 00 0E 00 06 05 01 12 0A 10 02 00 02 00 01 84 00 00 10 00 04 00 10 12 34
03 00 00 16 02 F0 80 32 03 00 00 00 02 00 02 00 01 00 00 05 01 FF
~~~

建议用 [S7.NetPlus](https://github.com/S7NetPlus/s7netplus) 先做独立适配验证。核对库是否校验引用号、逐项错误、协商限额、原生位写、断线取消以及写入是否可能重发。向量用于验证客户端与独立服务端，引用号、读取拆分方式可随库变化。对库未暴露或不能保证的行为，报告能力缺口，禁用受影响的写操作。

## 2. Mitsubishi MC 和 SLMP

### 为什么共用实现

[MELSEC SLMP 参考手册 SH-080956 第 1 章](https://dl.mitsubishielectric.com/dl/fa/document/manual/plc/sh080956eng/sh080956engn.pdf#page=10)说明 SLMP 3E、4E 与 MC 的 QnA 兼容 3E、4E 报文格式相同。保留 McTcp 与 SlmpTcp 两个入口，以相同的帧、命令和路由组件处理该交集。设备系列、设备号进制和支持的子命令由配置决定。MC 1E、串口帧、SLMP 扩展帧及标签访问均须独立评估。

建议本批实现 TCP 二进制 3E 与 4E。以 Q/L 兼容的短设备规格为第一组，iQ-R 长设备规格单独核验。端口来自 PLC 工程的开放设置，强制显式配置。网络号、目标站、模块 I/O 号、模块站号按实际路径填写。禁止靠重试轮换帧类型、端口或 PLC 系列。

### 帧和命令

| 字段 | 字节 | 说明 |
|---|---:|---|
| 子头 | 2 或 6 | 3E 请求 50 00，响应 D0 00。4E 请求 54 00，响应 D4 00，各追加序号 LE16 和保留 00 00 |
| 路由 | 5 | 网络号 1、目标站 1、目标模块 I/O 号 LE16、模块站号 1。示例直连路由为 00 FF FF 03 00 |
| 请求或响应数据长 | 2 | LE16，从下一字段开始计算到末尾。3E 整帧为 9 加数据长，4E 为 13 加数据长 |
| 请求 | 可变 | 监视定时器 LE16，以 250 ms 为单位，随后是命令和子命令各 LE16、设备规格、点数 LE16、可选写数据。0010H 表示 4 秒，客户端超时需覆盖设备等待和链路余量 |
| 响应 | 可变 | 结束码 LE16，0000H 成功。失败按错误报文解析，保留原始结束码，不能把错误详情当成数据 |

[子头与序号](https://dl.mitsubishielectric.com/dl/fa/document/manual/plc/sh080956eng/sh080956engn.pdf#page=21) · [路由及请求格式](https://dl.mitsubishielectric.com/dl/fa/document/manual/plc/sh080956eng/sh080956engn.pdf#page=24) · [响应格式](https://dl.mitsubishielectric.com/dl/fa/document/manual/plc/sh080956eng/sh080956engn.pdf#page=29)

- 批量读 0401H，线序 01 04。批量写 1401H，线序 01 14。短规格字 / 位子命令为 0000H / 0001H，设备号 LE24 加 1 字节设备码。长规格为 0002H / 0003H，设备号 LE32 加 2 字节设备码。4E 并不意味着必须使用长规格。
- 常见短规格中 D 为 A8H、M 为 90H，按十进制编号。Q/L 配置的 X、Y 分别为 9CH、9DH，按十六进制，例如 X20 表示 32。FX 等不同编号规则须有单独机型表。禁止把 `D100.3` 自动转换成 `M100`。字内位初版只读。
- 字数据每字节序为 LE，双字默认低字先，跨字解释由点表确定。位单位按每点一个半字节编码，先高后低。ON、OFF、ON 编为 `10 10`，3 点占 2 字节，最后低半字节为填充。不能套用 Modbus 线圈位压缩。字单位读取位设备时一个字覆盖 16 位，初版按位单位读取以避免对齐差异。
- 3E 每连接只允许一笔请求，超时后丢弃连接。4E 也先串行，校验序号再交付。两个入口都按路由、设备码、单位和连续区间合并，数量上限取具体机型命令表、帧限和项目配置的最小值。每笔写只覆盖一个逻辑点。

设备规格、点数、位单位示意和读写命令见[手册第 5 章](https://dl.mitsubishielectric.com/dl/fa/document/manual/plc/sh080956eng/sh080956engn.pdf#page=46)。ASCII 模式使用文本子头、字段定宽及各自的设备码规则，不能把整条二进制报文转成十六进制字符串。本批不启用 ASCII 和 UDP。

### 测试向量 M1 至 M6

依次为 3E 读 D100 一个字及应答，3E 写 D100 一个字及应答，4E 读 M100 起 3 位及应答。4E 序号为 1234H。字值为 1234H。

~~~text
50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 64 00 00 A8 01 00
D0 00 00 FF FF 03 00 04 00 00 00 34 12
50 00 00 FF FF 03 00 0E 00 10 00 01 14 00 00 64 00 00 A8 01 00 34 12
D0 00 00 FF FF 03 00 02 00 00 00
54 00 34 12 00 00 00 FF FF 03 00 0C 00 10 00 01 04 01 00 64 00 00 90 03 00
D4 00 34 12 00 00 00 FF FF 03 00 04 00 00 00 10 10
~~~

## 3. Omron FINS/UDP

以 CS/CJ 系列兼容的内存区域命令为基线。FINS/UDP 直接在一个 UDP 数据报中传送 FINS 帧，常用目标端口 9600 可配置。与 FINS/TCP 的节点握手和额外包头分开处理。须显式指定本机网卡、源节点和目标节点，核对 PLC 的地址转换方式、节点表及返回路由。不能从 IP 末段一律推导节点号。[Omron W421 以太网应用手册第 7 节](https://assets.omron.eu/downloads/latest/manual/en/w421_cj1w-etn21_cs1w-etn21_ethernet_units_-_construction_of_applications_operation_manual_en.pdf#page=189)

### 报文和地址

| 偏移 | 字段 | 规则 |
|---|---|---|
| 0–2 | ICF、RSV、GCT | 示例请求 80 00 02，要求响应。正常响应 ICF 常为 C0，按方向、响应标志和路由验证，GCT 可随转发改变 |
| 3–5、6–8 | DNA、DA1、DA2，SNA、SA1、SA2 | 目标与源的网络、节点、单元各 1 字节。直连示例网络 00，CPU 单元 00。响应检查返回方向的地址 |
| 9 | SID | 8 位服务标识。按会话分配，回包须匹配。处理回绕与迟到报文 |
| 10–11 | MRC、SRC | 01 01 读取，01 02 写入 |
| 请求 12 起 | 区域码、字编号、位号、元素数、可选数据 | 分别为 1、2、1、2、N 字节。字编号及数量 BE16。字访问位号为 00 |
| 响应 12 起 | 主结束码、次结束码、可选数据 | 完整判断两字节结束码。初版仅 00 00 作为无附加条件成功，其他返回保留原码及可能的状态标志，不能笼统断定写入未执行 |

| 区域 | 字码 / 位码（十六进制） | 例子 |
|---|---|---|
| DM | 82 / 02 | D100、D100.03 |
| CIO | B0 / 30 | CIO10、CIO10.00 |
| WR | B1 / 31 | W20、W20.15 |
| HR | B2 / 32 | H20、H20.03 |
| AR | B3 / 33 | A20，初版只读并按机型限制 |

字编号按十进制解析，位号 0 至 15。每字高字节先行，位访问每点 1 字节的 00 或 01。32 位变量须配置相邻字的顺序，不能从 BE16 推断。对 DM 位写、区域范围、读写限额按具体 CPU 和路由核验。未核验的 EM 银行、时钟与特殊区暂不提供。详见 [Omron W342 第 5-3 节内存区域及 01 01、01 02 命令](https://assets.omron.eu/downloads/latest/manual/en/w342_cs_cj_cp_nsj_communications_commands_reference_manual_en.pdf#page=192)。

### 测试向量 F1 至 F4

直连测试节点源 10、目标 20，读写 D100 一个字。SID 分别为 21H、22H。字值为 1234H。

~~~text
80 00 02 00 14 00 00 0A 00 21 01 01 82 00 64 00 00 01
C0 00 02 00 0A 00 00 14 00 21 01 01 00 00 12 34
80 00 02 00 14 00 00 0A 00 22 01 02 82 00 64 00 00 01 12 34
C0 00 02 00 0A 00 00 14 00 22 01 02 00 00
~~~

### UDP 特有约束

连接状态来自匹配的有效应答。按本地绑定与远端路由协调 SID，校验来源端点、方向、节点、单元、SID、命令和精确数据长度。丢弃重复、错站和乱序的旧响应，不能用它们刷新质量。超时 SID 在配置的迟到保护期内不复用，耗尽时排队或拒绝发送。回绕后的任意长延迟无法只靠 8 位 SID 消除，低速单请求方式仍要限制队列与等待。

读失败可按后续轮询重新获取。写出后超时一律进入未知处理，禁止重发。对会产生一次性动作的命令，须由 PLC 侧业务序号和反馈去重。按路径 MTU 和命令限额控制单帧大小，初版不跨网自动路由，也不广播寻找设备。
