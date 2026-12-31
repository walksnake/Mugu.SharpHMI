# SharpHMI 驱动集成与 XAML 设计

[评审总览](index.md) · [S7、MC / SLMP、FINS](plc-frames.md) · [ADS 与 UA](symbolic-protocols.md)

本页介绍驱动的集成设计。实际交付的 API 见[契约源码](../../../src/SharpHMI/Abstractions/DriverSamples.cs)，可编译配置见[七站 XAML](../../../examples/SharpHMI/ProtocolDemo/App.xaml)。页面沿用现有标记扩展。

## 1. 最小改动

| 现有行为 | 建议调整 | 旧应用的处理 |
|---|---|---|
| [Device 和 Tag](../../../src/SharpHMI/Abstractions/Drivers.cs) 包含站号、寄存器数等 Modbus 参数 | 各增加一个 `Options` 集合。元素为可序列化的 `DriverOption`，含 Key、Value。复用 Tag.Address 存原生地址 | 未设 Driver 的设备继续默认为 ModbusTcp，现有 Area、Offset、Bit 及初始值不动 |
| [HmiResources](../../../src/SharpHMI/Wpf/HmiResources.cs) 每个 Application 一份。[HmiEngine](../../../src/SharpHMI/Core/HmiEngine.cs) 用 JSON 冻结配置 | 在 [WPF 声明层](../../../src/SharpHMI/Wpf/Declarations.cs) 增加 h:Option。只冻结普通数据。协议插件在 Create 阶段转成私有强类型配置和读计划 | 不向 Core 增加厂商依赖，保留设计器无连接和每站一个驱动实例 |
| [Composition](../../../src/SharpHMI/Core/Composition.cs) 解析内置清单及外部插件，默认加载上下文按导出接口注册 | 每个新增包导出一个 IDriverProvider。保持 Supports、Create 和 Contract 1。启动前核对每个 Driver 恰好一个提供者 | 不修改现有 ModbusProvider 和 Operations。已编译旧插件要纳入二进制兼容测试 |
| [StationLoop](../../../src/SharpHMI/Core/StationLoop.cs) 逐站串行读写，故障后退避 | 保留站锁，增加可选的详细采样路径与显式会话变化信号 | 旧驱动原样走 ReadAsync 和 WriteAsync |
| [WriteCoordinator](../../../src/SharpHMI/Core/WriteCoordinator.cs) 发一次并轮询回读 | 新驱动可提供有结果的写入与独立新读。预览时开始验证原生写能力。提交前复核身份和范围 | 保留 [WriteState](../../../src/SharpHMI/Core/WriteTicket.cs) 的五个值，现有确认、权限和审计继续使用 |

**选择通用选项集合的理由**　现有 Device 和 Tag 要经过声明层和 JSON 冻结。若直接传入运行时驱动对象或派生配置，只按基类序列化可能漏掉连接参数。集合保持依赖方向稳定，代价是键名缺少编译期提示。因此每个提供者必须有自己的键表、类型、默认值、范围、互斥检查和诊断。启动一次性报告设备、点位、键和原因，不能悄悄忽略拼写错误。

### 配置校验

- 通用层只解释 Id、Driver、轮询、超时、时效、权限和逻辑类型。Host、Port 由对应驱动解释。S7 和 FINS 示例显式填写端口，MC / SLMP 必填。ADS 读 NetId、AmsPort，UA 读 EndpointUrl。不要把 502 当作新协议端口。新增设备声明须能区分未设置和显式设置，可在冻结前记录显式赋值并在冻结后按协议读取，避免默认字段被 JSON 回填误判。
- 新协议要求原生 Address。旧 Modbus 默认的 HoldingRegister、UnitId、字序及功能码不参与新驱动编译。主动混填互斥字段必须报错。对字内位、长度、符号、浮点宽度、有效写区和超时组合做静态验证。地址越界或截断直接拒绝。
- `DriverOption` 的 Key 使用固定拼写，每一作用域内禁止重复。Value 用不受界面语言影响的格式，站号、槽位、端口为十进制。MC 路由示例的 0x 前缀为十六进制。设备和点位的多字顺序选项以点位覆盖设备为准。不允许在 XAML、清单和日志中保存口令、私钥或访问令牌。
- 配置转换后计算物理目标标识。S7 按区域、DB、位区间，MC 按路由、设备码、区间，FINS 按节点、区号、位区间，ADS 按目标和校验后的符号，UA 按服务器身份、命名空间 URI 和标识。一个物理目标只允许一条可写定义。重复逻辑别名、跨站相同端点的已知重叠写区在启动或解析后拒绝。不同协议指向同一物理设备时无法自动推断所有别名，工程须指定唯一写入方。
- 生产信息由宿主的凭据提供器按 CredentialRef、CertificateRef、TrustListRef 取用。已有企业凭据服务可经 Configure 注入，纯 XAML 应用使用默认提供器读取预先部署的引用。未配置则阻止相应站连接。

## 2. App.xaml 混合协议示例

以下为拟议资源片段，放在 Application.Resources 的 ResourceDictionary.MergedDictionaries 下。地址属于文档示例网段。每个设备都有自己的 Level，约定原始单位相同。示例只允许 S7 的 HighLimit 写入，所有其他点默认只读。三菱端口为示意值。

~~~xml
<h:HmiResources xmlns:h="urn:mugu:sharphmi">
  <h:HmiResources.Devices>
    <h:Device Id="Legacy" Driver="ModbusTcp" Host="192.0.2.10" Port="502" UnitId="1">
      <h:Device.Tags>
        <h:Tag Id="Level" Area="InputRegister" Offset="0" Type="UInt16"/>
      </h:Device.Tags>
    </h:Device>

    <h:Device Id="Siemens" Driver="S7Classic" Host="192.0.2.11" Port="102"
              TimeoutMs="2000" AllowWrites="True">
      <h:Device.Options>
        <h:Option Key="Cpu" Value="S71500"/>
        <h:Option Key="Rack" Value="0"/>
        <h:Option Key="Slot" Value="1"/>
      </h:Device.Options>
      <h:Device.Tags>
        <h:Tag Id="Level" Address="DB1.DBW2" Type="UInt16"/>
        <h:Tag Id="HighLimit" Address="DB1.DBW4" Type="UInt16"
               Access="ReadWrite" Minimum="10" Maximum="1000"/>
      </h:Device.Tags>
    </h:Device>

    <h:Device Id="MitsuQ" Driver="McTcp" Host="192.0.2.12" Port="5010" TimeoutMs="5000">
      <h:Device.Options>
        <h:Option Key="Frame" Value="3E"/>
        <h:Option Key="DeviceSpec" Value="QCompatible"/>
        <h:Option Key="ModuleIo" Value="0x03FF"/>
        <h:Option Key="MonitorTicks" Value="16"/>
      </h:Device.Options>
      <h:Device.Tags>
        <h:Tag Id="Level" Address="D100" Type="UInt16"/>
      </h:Device.Tags>
    </h:Device>

    <h:Device Id="MitsuLine" Driver="SlmpTcp" Host="192.0.2.13" Port="5011" TimeoutMs="5000">
      <h:Device.Options>
        <h:Option Key="Frame" Value="4E"/>
        <h:Option Key="DeviceSpec" Value="QCompatible"/>
        <h:Option Key="MonitorTicks" Value="16"/>
      </h:Device.Options>
      <h:Device.Tags>
        <h:Tag Id="Level" Address="D100" Type="UInt16"/>
        <h:Tag Id="Ready" Address="M100" Type="Bool"/>
      </h:Device.Tags>
    </h:Device>

    <h:Device Id="Omron" Driver="FinsUdp" Host="192.0.2.20" Port="9600">
      <h:Device.Options>
        <h:Option Key="Profile" Value="CsCj"/>
        <h:Option Key="LocalAddress" Value="192.0.2.30"/>
        <h:Option Key="LocalPort" Value="9600"/>
        <h:Option Key="SourceNode" Value="30"/>
        <h:Option Key="DestinationNode" Value="20"/>
      </h:Device.Options>
      <h:Device.Tags>
        <h:Tag Id="Level" Address="D100" Type="UInt16"/>
        <h:Tag Id="Ready" Address="W20.03" Type="Bool"/>
      </h:Device.Tags>
    </h:Device>

    <h:Device Id="Beckhoff" Driver="TwinCatAds">
      <h:Device.Options>
        <h:Option Key="NetId" Value="192.0.2.14.1.1"/>
        <h:Option Key="AmsPort" Value="851"/>
        <h:Option Key="Acquisition" Value="Poll"/>
      </h:Device.Options>
      <h:Device.Tags>
        <h:Tag Id="Level" Address="GVL.Tank.Level" Type="UInt16"/>
      </h:Device.Tags>
    </h:Device>

    <h:Device Id="Plant" Driver="OpcUa" TimeoutMs="5000">
      <h:Device.Options>
        <h:Option Key="EndpointUrl" Value="opc.tcp://192.0.2.15:4840/Plant"/>
        <h:Option Key="SecurityMode" Value="SignAndEncrypt"/>
        <h:Option Key="SecurityPolicy" Value="Basic256Sha256"/>
        <h:Option Key="CertificateRef" Value="PlantHmi"/>
        <h:Option Key="TrustListRef" Value="PlantServers"/>
        <h:Option Key="CredentialRef" Value="PlantViewer"/>
        <h:Option Key="Acquisition" Value="Subscribe"/>
      </h:Device.Options>
      <h:Device.Tags>
        <h:Tag Id="Level" Address="s=Tank.Level" Type="UInt16" MaxAgeMs="6000">
          <h:Tag.Options>
            <h:Option Key="NamespaceUri" Value="urn:example:plant"/>
          </h:Tag.Options>
        </h:Tag>
      </h:Device.Tags>
    </h:Device>
  </h:HmiResources.Devices>
  <h:HmiResources.Calculations>
    <h:ComputedTag Id="Delta" Function="Subtract" Args="Siemens.Level,Omron.Level"
                   MaxAgeMs="1500" MaxSkewMs="400"/>
  </h:HmiResources.Calculations>
  <h:HmiResources.Actions>
    <h:PointAction Id="SetLimit" Target="Siemens.HighLimit" Operation="Write"
                   Function="Multiply" Args="$input,10" Confirm="True"/>
  </h:HmiResources.Actions>
</h:HmiResources>
~~~

MC 的默认直连路由建议为 Network=0、Station=255、ModuleIo=0x03FF、ModuleStation=0。FINS 源和目标 Network、Unit 默认 0，GCT 默认 2。UA 的 SecurityPolicy 短名由插件映射到准确策略 URI，只选择与服务器和部署要求匹配的端点。若证书身份为 DNS 名，应配置相符的主机名。示例仅说明形态，不预设目标设备已开放这些能力。

### 页面保持不变

~~~xml
<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:h="urn:mugu:sharphmi">
  <TextBlock Text="{h:Read Siemens.Level}"/>
  <TextBlock Text="{h:Read Omron.Level}"/>
  <TextBlock Text="{h:Read Calc.Delta}"/>
  <TextBlock Text="{h:Read Plant.Level}"/>
  <TextBox Name="LimitDraft" h:Keyboard.Layout="Decimal"/>
  <Button Content="预览并确认上限" Command="{h:Invoke SetLimit}"
          CommandParameter="{Binding ElementName=LimitDraft, Path=Text}"/>
  <TextBlock Text="{h:WriteResult Siemens.HighLimit}"/>
</StackPanel>
~~~

输入 85.5 后预览原始值 855，按设备身份和点位授权确认。若 Siemens 更换为另一协议设备，只要保留逻辑站名、点名、类型和工程单位，页面与计算可以复用。设备原始量程或单位变化时应同步修订换算和配方映射。

## 3. 采集与质量契约

建议将以下可选契约放入 Abstractions，代码为接口草图。实现新契约的驱动仍提供 IPointDriver 兼容入口。旧引擎调用兼容入口时只能返回正常样本，不能用默认值填充坏点。

~~~csharp
// 单点带质量和时间，不能把一次发布等同于全部点刚刚采样。
public sealed record DriverSample(string Id, object? Value, PointQuality Quality,
    string NativeStatus, long ObservedAt, DateTimeOffset? SourceUtc, DateTimeOffset? ServerUtc);

// 区分全量采集、通知增量和保活，避免未变化的点被误判为缺失。
public sealed record DriverBatch(long Epoch, long Sequence, BatchKind Kind,
    IReadOnlyList<DriverSample> Samples);

// 保留原有按站调度，新驱动按请求类型提供采样证据。
public interface IDetailedPointDriver : IPointDriver
{
    // Poll、Drain、Baseline 和 Verify 具有不同的新鲜度要求。
    Task<DriverBatch> AcquireAsync(ReadIntent intent, string? tagId, CancellationToken token);
}
~~~

- `PointQuality` 取 Good、Uncertain、Bad。引擎继续让 [Sample.IsGood](../../../src/SharpHMI/Abstractions/Points.cs) 在 Error 为空时为真。新增状态、协议码和时间使用附加属性，维持原构造和解构方式。坏点保留上次值供排障，显示无效，不能驱动计算、正常告警恢复和写入。旧插件也需回归测试。
- `ObservedAt` 使用注入的同一 TimeProvider 单调时钟，在收到原始样本时记录。源时间和服务器 UTC 仅作附加证据。禁止将不同主机 UTC 直接用于跨站 MaxSkewMs。全量报告缺项判坏，增量缺项保持原时间，保活只更新会话健康度。没有新值时，正常保活也不能无限延长样本有效期。
- 轮询站按配置间隔读。订阅站由 SDK 回调写入有界队列，StationLoop 串行提取。建立订阅期间缓冲通知，先读基线，再按可证明的先后顺序合并。无法排序的点重新读。稳定不变化的点在过期前安排主动刷新，建议首次在 MaxAgeMs 的一半触发。依据可接受的链路延时、刷新时长和服务器修订周期检查配置。
- `Epoch` 为驱动会话代，`Sequence` 为本次会话归一化的批次序号。单个 ADS 通知句柄或者 UA 订阅的原始序号由各自驱动检查，不能直接作为全站序号。重连、符号重新解析或命名空间重新绑定应推进 StationLoop.Generation，即使本轮没有抛异常。旧代回调和旧确认票据均失效。
- 会话离线才使整站失效。S7 逐项错误、ADS Sum 子项错误和 UA 单节点 Bad 只影响该点，MC 或 FINS 整段失败只影响对应段。只写站应配置独立反馈或可核对状态的健康探针，不以空结果判在线。
- 超时覆盖排队策略、连接、读写和 SDK 取消。站级取锁等待与线上请求分别计时。共享 FINS 套接字的驱动可用 OwnsTimeout 接管线上超时，但仍应限制等待和整个轮次。分批多次读取必须有总预算。一个站的失联不拖住其他站。
- 通知队列溢出、序号缺口或代次切换使受影响点暂时失效。恢复读不能重建已丢失的瞬时告警。需要保证捕获的事件必须在 PLC 锁存或另设事件序列。采样、归并、转换都在后台执行，界面只收快照。

## 4. 写入与配方

[既有预览和提交](../../../src/SharpHMI/Core/WriteCoordinator.cs)保留。新驱动需要明确区分发送前失败与结果未知。建议新增可选 `IWriteEvidenceDriver.WriteOnceAsync`，携带本地请求号、期望会话代和已验证类型，返回 NotSent、Rejected、Unknown 或 Acknowledged 及原始状态。提交时不得在驱动内部切换会话后继续写。不能确定是否已发送时按 Unknown 处理。

| 证据 | 行为 |
|---|---|
| 本地禁止、类型不合、排队取消、明确未发出 | NotSent，释放占用 |
| 匹配回应且协议明确拒绝本项 | Rejected，保留原生错误码 |
| 发出后断线、超时、标识不匹配或不明部分提交 | Unknown，锁定冲突目标，等待独立核对。任何层都不自动补发 |
| 正确应答，无回读条件，或写后读取失败 | Acknowledged，展示受理与回读未确认。保留异步受理的附加说明 |
| 同一会话在应答后发起独立读取，样本有效且按原生表示核对相等 | 由协调层升级为 Readback。不能使用旧缓存、相等的前值或仅有的通知当作独立读取 |

回读时序由站锁保证。记录写应答后的本地时间界限，隔离此前已入队的通知。对缺少顺序证据的后续旧通知，重新读取目标再解除隔离。Verify 必须走显式读 API，UA 要求 maxAge=0。无法证明新读时保留 Acknowledged。写后读取一致说明此刻数值相符，不能证明某一脉冲已被设备消费。

只有具备原生位写或独立 BOOL 符号的点才开放置位、复位。整字中的只读位不自动执行读改写。Toggle、累加等依赖原值的动作若没有 PLC 侧互锁或专用命令点，默认禁用其并发写入。执行前核对 [PointValues](../../../src/SharpHMI/Core/PointValues.cs) 的逻辑类型、协议长度、字符串编码和范围，写回比较按确定的编码精度执行。

配方沿用 [DeviceActions 与 IDeviceCommit](../../../src/SharpHMI/Production.Abstractions/Recipes.cs)。按站预览、授权、分项执行、核对和审计。部分成功明确列出已确认、拒绝、未知和未发送项，未知出现后暂停该站其余关联步骤。跨站不承诺原子性。只有具备 PLC 侧暂存区、请求号、采纳和状态查询的现场工程才能声明整站提交。站名相同但物理地址、类型或单位发生改变时，要求重新审核映射与未决记录。
