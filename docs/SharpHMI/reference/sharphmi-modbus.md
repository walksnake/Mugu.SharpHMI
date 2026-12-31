# SharpHMI 通用 Modbus 客户端

[驱动工程](../../../src/SharpHMI/Plugins/Modbus/Mugu.SharpHMI.Modbus.csproj) · [独立模拟从站](../../../tests/SharpHMI/TestFixtures/Slave/ModbusSlave.cs) · [定向测试](../../../tests/SharpHMI/IntegrationTests/Modbus/ModbusTests.csproj)

驱动通过 `Mugu.SharpHMI.Modbus.ModbusProvider` 提供 TCP、物理串口 RTU 和 RTU 透传三种模式。应用在 `App.xaml` 统一注册设备和点表。页面绑定逻辑点名，不使用厂商地址别名。下例假定只接入两个本地测试从站，端口和数据区需与实际服务端一致。

## 1. 设备与点表

在 `App.xaml` 根节点声明 `xmlns:h="urn:mugu:sharphmi"`，把以下资源放入 `Application.Resources` 的 `ResourceDictionary.MergedDictionaries`。

~~~xml
<h:HmiResources>
    <h:HmiResources.Devices>
        <h:Device Id="A" Driver="ModbusTcp" Host="127.0.0.1" Port="15501" UnitId="1"
                  PollIntervalMs="200" TimeoutMs="1000">
            <h:Device.Tags>
                <h:Tag Id="Level" Area="InputRegister" Offset="0" Type="UInt16"/>
            </h:Device.Tags>
        </h:Device>
        <h:Device Id="B" Driver="ModbusTcp" Host="127.0.0.1" Port="15502" UnitId="1"
                  PollIntervalMs="250" TimeoutMs="1000" AllowWrites="True">
            <h:Device.Tags>
                <h:Tag Id="Level" Area="HoldingRegister" Offset="0" Type="UInt16"/>
                <h:Tag Id="HighLimit" Area="HoldingRegister" Offset="40" Type="UInt16"
                       Access="ReadWrite" Minimum="10" Maximum="1000"/>
                <h:Tag Id="BatchName" Area="HoldingRegister" Offset="70" Type="String"
                       WordCount="16" Encoding="UTF-8" Access="ReadWrite" WriteMode="Multiple"/>
                <h:Tag Id="MuteRequest" Area="Coil" Offset="20" Type="Bool" Access="ReadWrite"/>
                <h:Tag Id="Muted" Area="DiscreteInput" Offset="21" Type="Bool"/>
            </h:Device.Tags>
        </h:Device>
    </h:HmiResources.Devices>
    <h:HmiResources.Calculations>
        <h:ComputedTag Id="BPercent" Function="Divide" Args="B.Level,10"/>
        <h:ComputedTag Id="Delta" Function="Subtract" Args="A.Level,Calc.BPercent"
                       MaxAgeMs="1000" MaxSkewMs="300"/>
    </h:HmiResources.Calculations>
    <h:HmiResources.Actions>
        <h:PointAction Id="ApplyLimit" Target="B.HighLimit" Function="Multiply" Args="$input,10"/>
        <h:PointAction Id="ApplyBatch" Target="B.BatchName" InputType="String"/>
    </h:HmiResources.Actions>
</h:HmiResources>
~~~

在窗口或用户控件中复用这份全局配置。示例里的名称与上面的点表对应。

~~~xml
<StackPanel>
    <TextBlock Text="{h:Connection B}"/>
    <TextBlock Text="{h:Read Calc.Delta}"/>
    <TextBox Name="Limit" h:Keyboard.Layout="Decimal"/>
    <Button Content="确认上限" Command="{h:Invoke ApplyLimit}"
            CommandParameter="{Binding ElementName=Limit, Path=Text}"/>
    <TextBlock Text="{h:WriteResult B.HighLimit}"/>
    <TextBox Name="Batch"/>
    <Button Content="确认批号" Command="{h:Invoke ApplyBatch}"
            CommandParameter="{Binding ElementName=Batch, Path=Text}"/>
    <TextBlock Text="{h:Read B.BatchName}"/>
    <Button Content="消音" Command="{h:Set B.MuteRequest}"/>
    <Button Content="取消消音" Command="{h:Reset B.MuteRequest}"/>
    <TextBlock Text="{h:Read B.Muted}"/>
</StackPanel>
~~~

`B.Level` 为 485、`A.Level` 为 72 时，B 罐液位为 48.5%，差值为 23.5 个百分点。上限输入 85.5，经换算写入 855，单寄存器情况下的预期请求为 `06 00 28 03 57`。反馈必须绑定设备实际提供的点。普通从站不会自动把线圈 20 复制到离散输入 21。

## 2. 映射与写入策略

| Area | 偏移单位 | 读 | 写 |
|---|---|---|---|
| Coil | 位 | FC01 | FC05、FC15 |
| DiscreteInput | 位 | FC02 | 只读 |
| HoldingRegister | 16 位字 | FC03 | FC06、FC16 |
| InputRegister | 16 位字 | FC04 | 只读 |

- `Offset` 是十进制零基偏移。手册若明确采用 40001 开始的一基参考号，40041 对应保持寄存器 40。手册若明确给出 FC03 的地址为十进制 40041，则填写 40041。多字点最后一个字的地址不能超过 65535。
- 位区用 `Bool`。读取寄存器内的某个位时选择寄存器区，使用 `Type="Bool" Bit="15"`。位号 0 是解码后的最低有效位。该读法不支持写入。
- `Int16`、`UInt16` 占一字，`Int32`、`UInt32`、`Float32` 占两字，`Int64`、`UInt64`、`Float64` 占四字。默认 `ByteOrder="BigEndian"`、`WordOrder="HighFirst"`，可改为 `LittleEndian` 或 `LowFirst`。点位设置覆盖设备设置，字节序只作用于数据。浮点数 85.5 采用 Float32 且低字在前时，物理字依次为 `0000 42AB`。
- `String` 必须声明固定 `WordCount`，每字两字节，默认 UTF-8，也可指定 ASCII。空白与大小写保留，遇到首个零字节结束，满缓冲区不需要额外终止符。读写前后对完整字段应用字序。32 字节能否容纳某个批号需按编码实测。拒绝非法编码、内嵌零字符或超长输入。短字符串重新写入会清零原有余量。
- `AllowWrites` 默认关闭，`Access` 默认为 ReadOnly。ReadWrite 允许读写，WriteOnly 不加入轮询。只写点无回读，若站上没有任何可读点，不能仅凭空读计划判断真实设备在线，应配置独立反馈或心跳。
- `WriteMode` 默认为 Auto，单个字或位用 FC06 或 FC05，多个字或位用 FC16 或 FC15。Single 限制为单个，Multiple 强制批量功能码。可通过 `AllowedFunctions="1,3,15,16"` 收紧允许项。读写位数上限分别为 2000 和 1968，字数分别为 125 和 123，设备的 `MaxReadBits`、`MaxWriteBits`、`MaxReadRegisters`、`MaxWriteRegisters` 可进一步限制。
- 读取合并同区连续或重复地址，遇到空洞及数量限制重新分组。多字点不拆分，批量写不填补未声明地址。同一驱动提供者中，具有相同传输、端点和站号的写目标不可重叠。不同主机别名或其他进程对同一设备的并发写入仍需设备侧约束。
- 收到明确拒绝时保留协议异常码。已发送后断线、超时、回显错误或无法判断结果的从站异常均需核对，驱动不会重放原写入，也不会尝试切换另一种写功能码。通信回执、回读和实际生效反馈应分别核对。

## 3. 三种传输

| 驱动名 | 参数及注意事项 |
|---|---|
| ModbusTcp | Host、Port、UnitId。MBAP 事务号、协议号、长度和单元标识必须与当前请求匹配。默认端口 502。标准 TCP 转串口协议网关通常选此模式 |
| ModbusRtu | PortName、BaudRate、DataBits、Parity、StopBits、UnitId。默认 COM1、9600、8 位数据、Even、1 停止位。支持 8 位数据，1 或 2 个停止位。校验和串口参数按设备手册配置 |
| ModbusRtuOverTcp | Host、Port、UnitId。仅用于透明传输原始 RTU 帧的 TCP 网关。保留站号和 CRC，不发送 MBAP |

RTU 使用单播站号 1 至 247。相同串口的多站设备必须使用同样的串行参数。一个应用内同一提供者按端点共享通道，各帧排队。取得通道后才消耗本帧的 `TimeoutMs`。物理串口在 19200 波特及以下按字符长度计算帧间和帧内间隔，高速时使用固定间隔，按操作系统毫秒精度向上取整。串口适配器延迟、流控和驱动调度仍须在真实设备上复验。RTU 透传按报文长度和 CRC 解析，不对 TCP 分包时间施加串行间隔限制。

## 4. 扩展与独立测试

- 宿主可在 HmiResources.Configure 中通过依赖注入登记 `IModbusValueCodec`。实现 `Words`、`Decode` 和 `Encode`，仅对所支持的扩展寄存器类型返回非零字数。编码器以高字、高字节在前处理数据，驱动负责转换物理字序。类型重复会在配置阶段拒绝。使用自定义类型写入还要确保宿主的候选值转换支持该类型。
- 底层 `ModbusDriver.WriteBatchAsync(IReadOnlyList<(Tag Tag, object Value)> points, CancellationToken token)` 可显式写一段同区连续点。使用原点表配置，按地址升序排列，拒绝空集、空洞、位宽冲突和超出单帧数量。底层接口不执行宿主授权、审批和审计。业务页面和配方应走应用命令服务，禁止把底层写入直接绑定到操作按钮。
- `tests/SharpHMI/TestFixtures/Slave` 的 `ModbusSlave` 仅绑定 127.0.0.1，默认动态端口。构造后通过 `Port` 获取端口号。可操作 `Inputs`、`Holdings`、`Coils`、`Discretes`，用 `AddUnit` 添加同网关站号，`Online` 模拟断线，`DropNextWriteResponse` 仅丢一次写应答。测试结束须释放实例。

从项目根目录运行以下定向测试。脚本仅设置当前进程的 SDK 临时目录、NuGet 官方源和项目内缓存。

~~~powershell
. ./scripts/SharpHMI/sharphmi-env.ps1
dotnet run --project tests/SharpHMI/IntegrationTests/Modbus -c Release
~~~

仅复验某一组时，在命令末尾加 `-- A16` 等参数。按通信方式和失败场景选择用例。

| 组别 | 检查内容 |
|---|---|
| A14 | PDU、地址与长度边界、字节布局、数值类型、读计划与扩展编码器 |
| A15 | TCP 分包、站号与事务校验、非法长度、异常码、双站隔离、取消和恢复 |
| A16 | 写功能、最大帧、连续写、权限、重叠地址、回显错误及丢应答后不重放 |
| A27 | CRC、串口配置与字符间隔、RTU 透传、多站排队及慢站恢复 |

回环测试使用独立实现的本机 TCP 与 RTU 透传模拟站。物理串口、实际网关、厂商 PLC、长时间负载和现场写入均须另验。

[第三方互操作测试](../../../tests/SharpHMI/IntegrationTests/CrossCheck/run.py)使用 moz 与 PyModbus 交叉验证 TCP 保持寄存器、低字在前的 UInt32 和非零偏移的线圈。
