# 三菱 MC、SLMP 与欧姆龙 FINS/UDP

[驱动设计与报文向量](../design/plc-frames.md) · [三菱工程](../../../src/SharpHMI/Plugins/Mitsubishi/Mugu.SharpHMI.Mitsubishi.csproj) · [欧姆龙工程](../../../src/SharpHMI/Plugins/Fins/Mugu.SharpHMI.Fins.csproj) · [多协议示例](../../../examples/SharpHMI/ProtocolDemo/App.xaml)

## 1. 引用和入口

按所需协议在 WPF 宿主中引用下表中的包。应用通过各包的清单加载驱动，现有点位绑定、计算、权限、确认和写后核对共用 SharpHMI 的服务。两包各自编译相同的分段、标量转换和会话代码，二者可以单独安装。

| 包 | Driver | 客户端范围 |
|---|---|---|
| Mugu.SharpHMI.Mitsubishi | McTcp、SlmpTcp | 二进制 3E、4E。短、长设备号两种规格。连续字或位读和单个逻辑点写 |
| Mugu.SharpHMI.Fins | FinsUdp | CS/CJ 兼容的内存区读 01 01 和写 01 02。使用 UDP，不带 FINS/TCP 握手 |

下例放在 App.xaml 的应用合并字典中。端口仅作本机示例，必须指向实际启用且允许访问的测试从站。仓库的 ProtocolDemo 在启动时分配回环端口并填写配置，不需要另外安装 PLC。下面的静态端口不会自动与动态端口匹配。

~~~xml
<h:HmiResources xmlns:h="urn:mugu:sharphmi">
    <h:HmiResources.Devices>
        <h:Device Id="Line" Driver="McTcp" Host="127.0.0.1" Port="15010"
                  PollIntervalMs="250" TimeoutMs="5000">
            <h:Device.Options>
                <h:Option Key="Frame" Value="3E"/>
                <h:Option Key="DeviceSpec" Value="QCompatible"/>
                <h:Option Key="ModuleIo" Value="0x03FF"/>
                <h:Option Key="MonitorTicks" Value="16"/>
            </h:Device.Options>
            <h:Device.Tags>
                <h:Tag Id="Level" Address="D100" Type="UInt16"/>
                <h:Tag Id="Ready" Address="M100" Type="Bool"/>
                <h:Tag Id="Flag" Address="D101.3" Type="Bool"/>
            </h:Device.Tags>
        </h:Device>
        <h:Device Id="Tank" Driver="FinsUdp" Host="127.0.0.1" Port="19600"
                  PollIntervalMs="250" TimeoutMs="1000" AllowWrites="True">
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
                <h:Tag Id="Limit" Address="D101" Type="UInt16" Minimum="10" Maximum="1000" Access="ReadWrite"/>
                <h:Tag Id="Ready" Address="W20.03" Type="Bool"/>
                <h:Tag Id="Batch" Address="D110" Type="String" WordCount="16" Encoding="UTF-8" Access="ReadWrite"/>
                <h:Tag Id="Flow" Address="D130" Type="Float32">
                    <h:Tag.Options>
                        <h:Option Key="WordOrder" Value="HighFirst"/>
                    </h:Tag.Options>
                </h:Tag>
            </h:Device.Tags>
        </h:Device>
    </h:HmiResources.Devices>
    <h:HmiResources.Calculations>
        <h:ComputedTag Id="Difference" Function="Subtract" Args="Line.Level,Tank.Level"
                       MaxAgeMs="1500" MaxSkewMs="500"/>
    </h:HmiResources.Calculations>
    <h:HmiResources.Actions>
        <h:PointAction Id="ApplyLimit" Target="Tank.Limit" Function="Multiply" Args="$input,10"/>
        <h:PointAction Id="ApplyBatch" Target="Tank.Batch" InputType="String"/>
    </h:HmiResources.Actions>
</h:HmiResources>
~~~

页面使用现有标记扩展。下例的 Difference 是原始量差，默认两站原值标度相同。显示百分比时应再按实际标度换算。

~~~xml
<StackPanel xmlns:h="urn:mugu:sharphmi">
    <TextBlock Text="{h:Read Calc.Difference}"/>
    <TextBox Name="Limit" h:Keyboard.Layout="Decimal"/>
    <Button Content="确认上限" Command="{h:Invoke ApplyLimit}"
            CommandParameter="{Binding ElementName=Limit, Path=Text}"/>
    <TextBlock Text="{h:WriteResult Tank.Limit}"/>
    <TextBox Name="Batch"/>
    <Button Content="确认批号" Command="{h:Invoke ApplyBatch}"
            CommandParameter="{Binding ElementName=Batch, Path=Text}"/>
    <TextBlock Text="{h:Read Tank.Batch}"/>
</StackPanel>
~~~

## 2. 三菱配置

MC 和 SLMP 在此处复用相同的 QnA 兼容帧。端口由设备工程决定。两个配置入口只在显式选择的帧型上工作，故障时不轮换协议。若要改成 4E 长规格，可使用 `Driver="SlmpTcp"`，同时选择 `Frame=4E` 和 `DeviceSpec=IqR`。

| Device.Options 键 | 默认值 | 说明 |
|---|---|---|
| Frame | 3E | 3E 或 4E，4E 额外核对序号和保留字段 |
| DeviceSpec | QCompatible | QCompatible 对应 24 位设备号和 8 位设备码，IqR 对应 32 位设备号和 16 位设备码。与帧型独立选择 |
| Network、Station | 0、255 | 一字节网络号和目标站号 |
| ModuleIo、ModuleStation | 0x03FF、0 | 16 位模块 I/O 号和一字节模块站号。0x 前缀表示十六进制 |
| MonitorTicks | 4 | 1 至 65535，每单位 250 ms。TimeoutMs 必须大于该等待时间，并为连接及本轮所有分段留出余量 |
| MaxWords、MaxBits | 960、3584 | 当前实现的每帧上限，允许按设备命令表下调。机型的真实限额需要另外核对 |
| WordOrder | LowFirst | 默认低字在前，可改 HighFirst |

| 区 | 示例 | 编号和权限 |
|---|---|---|
| D | D100、D101.3 | 十进制字。字内位号 0 至 15，使用 Bool。默认只读，可显式启用 PLC 协作位写 |
| M | M100 | 十进制原生位，支持经授权单点置位与复位 |
| X | X20 | 十六进制输入位，X20 表示偏移 32，只读 |
| Y | Y2F | 十六进制输出位，Y2F 表示偏移 47。只有明确启用写入的目标才允许写 |

字内按低字节在前解码。位单位每个点占一个半字节，第一点位于高半字节。单一连接只保留一个在途请求。应答子头、目的路由、帧长、4E 序号或数据格式异常会关闭原 TCP 连接，后续采样重建。仅单段返回非零结束码时保留状态码，其他正常段仍可用。ASCII、1E、UDP、串口、标签访问与 FX 特有编号规则未启用。地址位宽限制不能替代目标控制器的软元件分配表。

### D 字内位读写

读取直接对 D 字取位。可写点示例为 `Id=D60_b0`、`Address=D60.0`、`Type=Bool`、`Access=ReadWrite`。设备还需启用 AllowWrites、`WordBitWrite=PlcHandshake`，并显式指定 `WordBitBase` 为专用区首字的数字编号。MaxWords 至少为 12。未配置时保留原始只读校验。未实现或猜测机型专属的 Native 位写命令。

**这是需要 PLC 配合的应用层约定。** 仅在 PLC 工程已实现该约定、保留独占区并核验命令范围时启用。每站仅一个写入者。普通 MC 批写只发往专用区，禁止将目标 D 字配置为专用区。以下均为相对字偏移。

| 偏移 | 归属 | 格式 |
|---|---|---|
| 0–7 | HMI | 16 字节请求号，沿用 .NET Guid 字节顺序 |
| 8–11 | HMI | 8–9 为 D 字号 UInt32 低字在前，10 为位号，11 为目标值 0 或 1 |
| 12 | 双方 | 空闲为 0。HMI 写完前 12 字后单独置 1。PLC 完成处理并写入应答后最后清零 |
| 13–21 | PLC | 13–20 回显同号请求，21 为 1 已处理或 2 已拒绝 |

PLC 须检查目标白名单与许可，仅更改目标位，重复请求号返回原结果。状态读取最多 20 次、间隔 10 ms，与整体超时取先到。忙碌、会话变化、丢应答或序号不符时不得自动重放。处理成功后引擎单独读取原地址。动作完成仍取工艺反馈。

本地验证命令为 `dotnet run --project tests/SharpHMI/IntegrationTests/MelsecFins -c Release -- WordBit Mitsubishi Shared Engine`。现场 CPU、固件、路由、PLC 逻辑和时序须另行核对。

## 3. 欧姆龙配置

| Device.Options 键 | 默认值 | 说明 |
|---|---|---|
| Profile | CsCj | 仅接受本批 CS/CJ 兼容配置 |
| LocalAddress、LocalPort | 必填、9600 | 显式本机单播 IPv4。LocalPort 为 0 时由系统分配，仅适合能向该端口返回应答的设备或模拟端 |
| SourceNode、DestinationNode | 均必填 | 两个站的节点号分别为 1 至 254。Host 同样使用明确的单播 IPv4，远端端口在 Device.Port 设置 |
| SourceNetwork、DestinationNetwork | 均为 0 | 网络号分别为 0 至 127 |
| SourceUnit、DestinationUnit | 均为 0 | 一字节单元号，默认 CPU 单元 |
| Gct | 2 | 路由计数 0 至 7，返回帧允许转发后变化 |
| MaxDatagram | 1200 | 配置范围为 20 至 1472 字节，按路径实际 MTU 下调。统一扣除 18 字节最大请求开销 |
| MaxWords、MaxBits | 490、990 | 各自可配置 1 至 990，取配置与数据报预算中较小值 |
| LateGuardMs | 3000 | 已超时或不可信请求的 SID 隔离时长，范围 1 至 600000 ms |
| AllowDmBitWrite | False | 仅在确认目标支持 DM 原生位写时主动开放。仍要求设备、点位和操作者均有权限 |
| WordOrder | 无 | 多字数值必须显式选择 HighFirst 或 LowFirst。单字始终高字节在前 |

| 区域 | 当前限定字编号 | 字 / 位码 | 示例 |
|---|---:|---|---|
| D、DM | 0–32767 | 82 / 02 | D100、DM100.03 |
| CIO | 0–6143 | B0 / 30 | CIO10、CIO10.00 |
| W、WR | 0–511 | B1 / 31 | W20、WR20.15 |
| H、HR | 0–511 | B2 / 32 | H20、HR20.03 |
| A、AR | 0–447 | B3 / 33 | A20，限定只读 |

字地址、位号采用十进制，位号只允许 0 至 15。原生位访问每点一个 00 或 01。地址与位码能编码不代表现场单元允许该项读写，特别是 CIO 映像及辅助区域。EM、FINS/TCP、Host Link 和自动地址搜索均不在本驱动范围内。

相同提供者下，同一显式本地绑定复用一个收包循环，多个逻辑站按服务标识分别等待。只有远端 IP 和端口、返回路由、方向、命令、SID、数据长度都符合要求的响应才交付。超时 SID 在保护期内不再分配，全部服务号耗尽时拒绝新发送。应用进程退出后不保留 SID 表。标识只有八位，任意长时间滞留的旧包可能在回绕后碰撞。一次性操作仍需 PLC 侧请求号或状态反馈去重。

## 4. 点表与写入验收

- 每站至少声明一个可读反馈或健康点。引擎冻结前要求显式提供 Host、Port 和原生 Address，不能同时填写 Modbus 的 Offset、Area、UnitId 或字序属性。多字顺序通过设备或点位 Options 中的 WordOrder 指定，点位优先。
- 支持 Bool、Int16、UInt16、Int32、UInt32、Float32、Int64、UInt64、Float64 与 String。文本使用 WordCount 指定连续字数，容量为字数乘二，默认 UTF-8，也支持严格 ASCII。按报文中的连续数据字节保存字符串，不对文本做数值字序翻转。遇首个零字节结束，写入自动清零尾部，禁止超长及内嵌零字符。
- 只合并同区、同单位的相邻或重复读取，遇未声明空洞、数据报或帧上限拆分，单点永不跨帧。原生位、整字和字内位按物理位区间判断写入冲突。相同端点与路由下的重叠写定义会在启动前拒绝。不同主机别名或跨协议实际指向同一设备的情况需由工程统一指定写入方。
- 设备 AllowWrites 默认关闭，点位 Access 默认 ReadOnly。提交按站串行，单次写入只处理一个逻辑点。发送前拒绝、明确的协议错误、结果未知和协议应答分别保留。已发送后丢包、断线和无法判断执行情况的结束码均按未知结果处理。重新连接只允许重新采集，不自动补发或回滚。
- 正确应答后若允许回读，协调器在同一代会话独立读取目标值。Readback 表示新采样与预览值匹配，不能替代设备生效反馈。WriteOnly 不参与采集与主动核对。

## 5. 定向测试与边界

[测试入口](../../../tests/SharpHMI/IntegrationTests/MelsecFins/MelsecFinsTests.csproj) · [独立模拟端](../../../tests/SharpHMI/TestFixtures/MelsecFins/MelsecFinsFixture.csproj)

[第三方互操作测试](../../../scripts/SharpHMI/test-protocol-crosscheck.ps1)另用 VirtualPLC 核对四种帧与设备组合、写后断线与重连。FINS/UDP 通过 moz 的共享设备和 PyModbus 反查完整字及邻位。

从项目根目录运行。默认执行这两个驱动的五个定向分组，追加 `-- Engine` 可单独复验清单加载和引擎集成。

~~~powershell
. ./scripts/SharpHMI/sharphmi-env.ps1
dotnet run --project tests/SharpHMI/IntegrationTests/MelsecFins -c Release
~~~

| 分组 | 已通过断言 | 已验证范围 |
|---|---:|---|
| Mitsubishi | 90 | M1–M6，3E 和 4E 分别组合短、长规格，奇数位，十六进制编号，非默认路由，分包和故障恢复 |
| WordBit | 1047 | 97 个模拟 D 字内位目标及全位号，握手发布前后丢应答、邻位变化、重复与错号、引擎独立回读 |
| Fins | 50 | F1–F4，按位与按字访问、位边界、路由、错来源、重复和迟到数据报、SID 回绕与耗尽、共享端口 |
| Shared | 88 | 地址冲突、数值和文本转换、分段错误隔离、显式新读、写入拒绝、丢应答后无重发 |
| Engine | 27 | 正式插件清单加载、专用区跨站冲突、混合站、冻结配置、确认取消、85.5 转换为 855 后读回、UTF-8 批号及超限预览 |

合计 1302 项断言。模拟端单独实现 TCP 与 UDP 协议，绑定本机回环动态端口，未引用被测驱动。长、短规格均为模拟通过。尚未连接厂商 PLC，具体机型、固件、CPU 参数、路由、可用区范围、设备端权限和实际吞吐均需隔离实机复验。
