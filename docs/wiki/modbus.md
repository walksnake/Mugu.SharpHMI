# Modbus 地址与数据编码

[SharpHMI Wiki](README.md)　/　09

本页以 B 罐上限为例，从设备手册的寄存器编号走到画面读数。先在[双罐模拟应用](../../examples/SharpHMI/README.md)复验，再把相同的核对方法用于自己的点表。

## 先确认传输方式

| 对端实际接受的帧 | 选择 | 关键字段 |
| --- | --- | --- |
| 带 MBAP 头的 TCP 请求 | `ModbusTcp` | `Host`、`Port`、`UnitId` |
| 物理串口上的 RTU 请求 | `ModbusRtu` | `PortName`、`BaudRate`、`DataBits`、`Parity`、`StopBits`、`UnitId` |
| TCP 透明传送完整 RTU 帧 | `ModbusRtuOverTcp` | `Host`、`Port`、`UnitId`。帧中保留站号与 CRC |

串口网关可能转换协议，也可能只透明传输。向设备方确认上位机一侧使用的帧格式。RTU 的单播站号为 1–247，共用同一串口的站必须使用相同的串口参数。共享通道会排队，不能简单把轮询周期当成每个请求都能达到的刷新时间。

## 把手册上的地址改写成点表

| 手册区域 | `Area` | `Offset` 单位 | 读功能码 | 可用写功能码 |
| --- | --- | --- | --- | --- |
| 线圈 | `Coil` | 位 | 01 | 05、15 |
| 离散输入 | `DiscreteInput` | 位 | 02 | 只读 |
| 保持寄存器 | `HoldingRegister` | 16 位字 | 03 | 06、16 |
| 输入寄存器 | `InputRegister` | 16 位字 | 04 | 只读 |

`Offset` 使用十进制零基偏移。如果手册明示保持寄存器参考号从 40001 开始，40041 对应 `40041 − 40001 = 40`。如果手册直接列出报文地址 40041，就应填 40041。先确认编号约定，再做减法。

把以下只读片段放在 `HmiResources.Devices` 中。它使用本机示例端口 `15502`，需要另有提供对应地址的本机从站。双罐宿主自行分配端口，独立工程不会自动接入它。

~~~xml
<h:Device Id="B" Driver="ModbusTcp" Host="127.0.0.1" Port="15502" UnitId="1"
    PollIntervalMs="250" TimeoutMs="800" AllowWrites="False">
    <h:Device.Tags>
        <h:Tag Id="Level" Area="HoldingRegister" Offset="0" Type="UInt16"/>
        <h:Tag Id="HighLimit" Area="HoldingRegister" Offset="40" Type="UInt16"/>
        <h:Tag Id="Muted" Area="DiscreteInput" Offset="21" Type="Bool"/>
        <h:Tag Id="Batch" Area="HoldingRegister" Offset="70" Type="String"
            WordCount="16" Encoding="UTF-8"/>
    </h:Device.Tags>
</h:Device>
~~~

若把这里的 `B` 改为 `PLC_B`，页面和动作中的全名也要一致。批号占 70–85 共 16 个寄存器，下一段不重叠的字段可从 86 开始。

## 用已知值校准编码

| 类型 | 占用字数 | 核对方法 |
| --- | --- | --- |
| `Bool` | 位区按位，寄存器位读取一个字 | 线圈用位偏移。寄存器中的位用 `Type="Bool" Bit="15"`，该方式只读 |
| `Int16` / `UInt16` | 1 | 用 `0x1234` 区分高低字节。用 `0xFFFE` 区分有符号 −2 和无符号 65534 |
| `Int32` / `UInt32` / `Float32` | 2 | 用 `0x11223344` 对照字序。浮点 85.5 高字在前为 `42AB 0000` |
| `Int64` / `UInt64` / `Float64` | 4 | 检查尾地址和设备支持的类型 |
| `String` | `WordCount` | 16 字为 32 字节，按编码后字节数检查长度，避免用字符数估算中文容量 |

字节序决定一个字内部的排列，字序决定多个字之间的先后。默认 `BigEndian`、`HighFirst`，点位设置可覆盖设备设置。对 `UInt32` 原值 `0x11223344`，期望数据字节如下。

| `ByteOrder` | `WordOrder` | 线上数据字节 |
| --- | --- | --- |
| `BigEndian` | `HighFirst` | `11 22 33 44` |
| `BigEndian` | `LowFirst` | `33 44 11 22` |
| `LittleEndian` | `HighFirst` | `22 11 44 33` |
| `LittleEndian` | `LowFirst` | `44 33 22 11` |

## 从只读到有确认的模拟写入

双罐示例的目标 `PLC_B.HighLimit` 允许写入。输入 85.5 后动作乘 10 得到 855，即 `0x0357`。偏移 40 为 `0x0028`，用单寄存器 FC06 时，请求 PDU 为 `06 00 28 03 57`。这个序列未包含 TCP 头或 RTU 帧字段。

1. 核对点位类型、上下限、访问权限和允许的功能码。`WriteMode="Auto"` 会根据单个或多个字、位选择功能码。设备只支持指定方式时再显式选择 `Single` 或 `Multiple`。
2. 在双罐示例预览后取消，确保写计数不变。再次确认，检查 B 罐上限的原始值以及画面百分数。
3. 如出现 `Unknown`，按[回执处理](writes.md)核对当前值。不要改变功能码后直接重发。

读取会合并同区的连续或重复地址，遇空洞或批量上限拆段。检查单个多字点是否跨越设备边界，避免用扩大的批次掩盖非法地址。更完整的批量上限、字符串处理和串口时序见[Modbus 手册](../SharpHMI/reference/sharphmi-modbus.md)和[驱动源码](../../src/SharpHMI/Plugins/Modbus/)。

---

[上一页 · 协议选型与七站验证](protocols.md)　｜　[下一页 · S7、MC、SLMP 与 FINS](plc.md)
