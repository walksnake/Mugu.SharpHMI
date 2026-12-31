# S7、MC、SLMP 与 FINS

[SharpHMI Wiki](README.md)　/　10

S7、三菱和欧姆龙驱动都用 `Tag.Address` 表达原生地址。以下配置放在 `HmiResources.Devices` 下，使用回环地址、示例端口和只读点。自行使用时需要匹配的服务端。想直接观察通信，请运行[七站示例](protocols.md)。

## 西门子 S7 Classic

引用 `Mugu.SharpHMI.S7`。使用经典绝对地址访问时，先确认目标工程提供兼容的数据区。本驱动不覆盖优化 DB 的符号访问。

~~~xml
<h:Device Id="Siemens" Driver="S7Classic" Host="127.0.0.1" Port="15102"
    PollIntervalMs="200" TimeoutMs="1000">
    <h:Device.Options>
        <h:Option Key="Cpu" Value="S71500"/>
        <h:Option Key="Rack" Value="0"/>
        <h:Option Key="Slot" Value="1"/>
    </h:Device.Options>
    <h:Device.Tags>
        <h:Tag Id="Level" Address="DB1.DBW2" Type="UInt16"/>
        <h:Tag Id="Enabled" Address="M10.3" Type="Bool"/>
    </h:Device.Tags>
</h:Device>
~~~

- 选择器有两种配置方法。使用 `Cpu`、`Rack`、`Slot`，或同时提供 `LocalTsap` 与 `RemoteTsap`。两组不能混用。当前 CPU 名称接受 `S7300`、`S7400`、`S71200`、`S71500`，仍要核实具体固件和工程配置。
- `DB1.DBW2` 从 DB1 的字节偏移 2 读取两个字节，下一连续字是 `DB1.DBW4`。位地址按字节内 0–7 编号。不要把同一段重叠的 DBW 与 DBX 同时声明可写。
- I、Q 映像只读。标准 STRING 读取使用 B 地址，点位选项显式给出 `Capacity` 和支持的单字节编码。它包含容量和当前长度两个头字节，不能按普通寄存器字符串解析。
- 单个 DB 不存在时，先查该点的 `NativeStatus` 和邻近点的质量。若整站无法建立连接，再查端口、选择器和对端开放范围。

[S7 点表与容量示例](../SharpHMI/reference/s7.md) · [S7 地址解析](../../src/SharpHMI/Plugins/S7/S7Point.cs)

## 三菱 MC 和 SLMP

引用 `Mugu.SharpHMI.Mitsubishi`。两个入口共用 TCP 二进制协议实现。下例明确选 3E 帧和 Q 兼容设备规格。

~~~xml
<h:Device Id="Mc" Driver="McTcp" Host="127.0.0.1" Port="15010" TimeoutMs="1500">
    <h:Device.Options>
        <h:Option Key="Frame" Value="3E"/>
        <h:Option Key="DeviceSpec" Value="QCompatible"/>
        <h:Option Key="MonitorTicks" Value="4"/>
    </h:Device.Options>
    <h:Device.Tags>
        <h:Tag Id="Level" Address="D100" Type="UInt16"/>
        <h:Tag Id="Flag" Address="D101.3" Type="Bool"/>
        <h:Tag Id="Ready" Address="M100" Type="Bool"/>
    </h:Device.Tags>
</h:Device>
~~~

| 决策 | 如何检查 |
| --- | --- |
| 帧型 | `3E` 和 `4E` 由对端配置决定，4E 还核对序号。七站里的 `SlmpTcp` 配 4E |
| 设备规格 | `QCompatible` 与 `IqR` 分别决定设备编号和设备码宽度。4E 也可以搭配 `QCompatible` |
| 超时 | 一个 `MonitorTicks` 为 250 ms，4 个为 1,000 ms。`TimeoutMs` 要大于它并留出连接和分段时间 |
| 进制 | D、M 用十进制。X、Y 用十六进制，`X20` 是偏移 32。X 只读 |
| 字内位 | `D101.3` 表示 D101 的第 3 位，位号 0–15。与原生 `M100` 访问方式不同 |

**读取 D 字内位不代表可以直接写入。** 默认只读。需要写入时，本库采用 PLC 配合的 `PlcHandshake` 约定，要求明确划出 22 个专用字、限定目标并核对请求号。没有匹配的 PLC 逻辑时保持只读。不要从示例猜测现场地址，也不要自行用旧整字覆盖相邻位。

[MC 参数与握手布局](../SharpHMI/reference/melsec-fins.md) · [位写实现](../../src/SharpHMI/Plugins/Mitsubishi/McWordBitWriter.cs)

## 欧姆龙 FINS/UDP

引用 `Mugu.SharpHMI.Fins`。除了 UDP 目标，还要指定本地网卡和 FINS 路由。下面的源节点 10、目标节点 20 仅用于模拟。

~~~xml
<h:Device Id="Omron" Driver="FinsUdp" Host="127.0.0.1" Port="19600" TimeoutMs="1000">
    <h:Device.Options>
        <h:Option Key="Profile" Value="CsCj"/>
        <h:Option Key="LocalAddress" Value="127.0.0.1"/>
        <h:Option Key="LocalPort" Value="0"/>
        <h:Option Key="SourceNode" Value="10"/>
        <h:Option Key="DestinationNode" Value="20"/>
        <h:Option Key="WordOrder" Value="LowFirst"/>
    </h:Device.Options>
    <h:Device.Tags>
        <h:Tag Id="Level" Address="D100" Type="UInt16"/>
        <h:Tag Id="Ready" Address="W20.03" Type="Bool"/>
        <h:Tag Id="Flow" Address="D130" Type="Float32"/>
    </h:Device.Tags>
</h:Device>
~~~

1. `Host` 和 `Port` 选择远端，`LocalAddress` 和 `LocalPort` 选择本机接收端。只有对端能回应动态源端口时才用 `LocalPort=0`。
2. 源、目标节点取 1–254。按工程核对网络号、单元号、节点映射和返回路径。不能仅凭 IP 推测节点。
3. `D100` 是字，`W20.03` 是位。多字数值如 `Float32` 必须显式选择 `WordOrder`。DM 位写默认未启用，AR 仅允许限定范围读取。
4. 遇到间歇超时，记录来源地址、节点和 SID，以及是否有迟到应答。有效批量同时受点数和数据报预算限制。

[FINS 区域和报文上限](../SharpHMI/reference/melsec-fins.md) · [FINS 驱动](../../src/SharpHMI/Plugins/Fins/)

## 用仓库内的模拟端定向检查

在本地依赖齐备时，下列两个命令分别运行 S7 专项与三菱字内位分组。只选与改动相关的命令。欧姆龙分组可把 `WordBit` 换成 `Fins`。

~~~powershell
pwsh -NoProfile -File scripts/SharpHMI/test-sharphmi.ps1 -Area S7 -Offline
dotnet run --project tests/SharpHMI/IntegrationTests/MelsecFins -c Release -- WordBit
~~~

---

[上一页 · Modbus 地址与数据编码](modbus.md)　｜　[下一页 · TwinCAT ADS 与 OPC UA](symbols.md)
