# SharpHMI 的 TwinCAT ADS 驱动

[多协议设计](../design/index.md) · [协议字段](../design/symbolic-protocols.md) · [驱动源码](../../../src/SharpHMI/Plugins/TwinCatAds/TwinCatAdsProvider.cs) · [回环站](../../../tests/SharpHMI/TestFixtures/TwinCatAds/AdsStation.cs)

## 1. 引用与运行条件

WPF 宿主引用 `Mugu.SharpHMI.TwinCatAds`，驱动入口为 `TwinCatAds`，协议服务通过官方 `Beckhoff.TwinCAT.Ads` 8.0.123 的 `AdsClient` 执行。该包以 MIT 许可分发，发布时保留 SDK 及各传递依赖的许可声明。

- 现场需要已配置并验证的本机 AMS Router、目标路由和回程路由。现场要求 Secure ADS 时，由既有路由实施策略。驱动不修改注册表、不建立系统路由、不改 PLC 运行状态、不执行程序下载。
- 目标身份由六字节 AMS Net ID 与 PLC 实例 AMS 端口组成。第一实例常见端口为 851，请按设备实际配置填写。不能填入 TCP 48898。设备不要声明 `Host`、`Port`、站号或 Modbus 专用字段。
- [独立回环测试夹具](../../../tests/SharpHMI/TestFixtures/TwinCatAds/TwinCatAdsFixture.csproj)仅在测试与示例中引用。它只在本机动态端口模拟最小子集，包括 Router 端口分配和 PLC 符号服务。正式安装程序不需要附带此夹具。接入真实设备前移除测试选项 `LoopbackRouterPort`。

## 2. 应用级点表

下例放入应用的设备集合。`h` 代表 `urn:mugu:sharphmi`。示例地址必须替换成已发布的现场符号。默认禁写，确认设备允许后再按项目策略逐项开放权限。

~~~xml
<h:Device Id="Beckhoff" Driver="TwinCatAds" PollIntervalMs="250" TimeoutMs="3000">
    <h:Device.Options>
        <h:Option Key="NetId" Value="192.0.2.14.1.1"/>
        <h:Option Key="AmsPort" Value="851"/>
        <h:Option Key="Acquisition" Value="Notify"/>
        <h:Option Key="NotificationCycleMs" Value="100"/>
        <h:Option Key="MaxBatchItems" Value="64"/>
    </h:Device.Options>
    <h:Device.Tags>
        <h:Tag Id="Level" Address="GVL.Level" Type="UInt16"/>
        <h:Tag Id="Limit" Address="GVL.Limit" Type="UInt16" Minimum="1" Maximum="1000"/>
        <h:Tag Id="Batch" Address="GVL.Batch" Type="String" Encoding="UTF-8">
            <h:Tag.Options>
                <h:Option Key="PlcType" Value="STRING"/>
                <h:Option Key="Capacity" Value="32"/>
            </h:Tag.Options>
        </h:Tag>
    </h:Device.Tags>
</h:Device>
~~~

| 设备选项 | 默认与约束 |
|---|---|
| `NetId` | 必填，六个点分十进制字节。拒绝全零、广播和非标准写法 |
| `AmsPort` | 851，目标 AMS 端口 1 至 65535，拒绝 48898 |
| `Acquisition` | 默认 `Poll`。选择 `Notify` 后按符号注册 OnChange 通知 |
| `MaxBatchItems` | 默认 128，每次 F080 最多 500 项 |
| `MaxBatchBytes` | 默认 32768，限制单批请求描述符与应答数据，允许 16 至 65535 字节 |
| `NotificationCycleMs` | 默认 100，允许 1 至 60000 毫秒。实际最小周期以设备能力为准 |
| `NotificationCapacity` | 默认 1024，允许 1 至 65536 条。队列溢出后标记通知缺口并重新取基线 |
| `LoopbackRouterPort` | 默认 0，使用已配置 Router。正值仅用于受控回环测试，目标地址固定为 127.0.0.1，单独注入当前客户端实例 |

| 点位类型 | 对应 PLC 声明 |
|---|---|
| `Bool` | BOOL，占 1 字节，仅接受 0 或 1 |
| `Int16`、`UInt16` | INT、UINT |
| `Int32`、`UInt32` | DINT、UDINT |
| `Int64`、`UInt64` | LINT、ULINT |
| `Float32`、`Float64` | REAL、LREAL，仅有限值 |
| `String` | 只读 STRING(n) 或 WSTRING(n)。点位选项 `Capacity` 必填，n 为 1 至 4095，不含终止符。窄字符串默认 UTF-8，也支持 ASCII、ISO-8859-1。宽字符串固定 UTF-16LE |

驱动仅开放已验证的标量及限长文本。拒绝结构体、未展开的数组、位域、指针和方法。符号名称不带空白或零字节，按不区分大小写的完整路径检查重复可写定义。映射到同一底层内存的不同符号需要由设备工程确保只有一个写入方。

## 3. 采集与写入证据

1. 先读运行状态和 F008 符号版本。逐点以 F009 查询符号，核对路径、PLC 类型名、ADS 类型号、字节数和只读标志。通过 F003 获取会话句柄。元数据缓冲区为 16 KiB。符号缺失和类型不匹配给出逐项错误，其他有效点继续采集。
2. 普通 F080 批量读按每项 12 字节的描述符提交。应答先排子项结果码，后排预留值空间。错误子项仍占其原始宽度。含旧句柄或会话变化时废弃原代次，读侧最多重建一次并发布新基线。
3. 通知按句柄和会话分发，记录源时间用于识别倒退。不同主机的时间不能直接证明设备通知与本机写应答的先后，因此对变化点重新发起批读，按真实接收时刻发布增量。同一周期内重复变化合并，保活不延长点位时效。引擎按有效期定期重新采集。ADS 没有可依赖的逐符号连续序号，无法侦测所有丢失的短脉冲。需要保留每次瞬变时应在 PLC 锁存或提供事件序号。
4. 支持单个标量写入。设备 `AllowWrites`、点位 `ReadWrite` 或 `WriteOnly`、宿主权限、PLC Run 状态、类型、上下限和会话代次均要符合要求。F005 仅写一次，收到成功应答后由引擎调用独立 F005 读核对。只写点只保留应答。断线、取消或响应不明确时结果为未知，禁止自动重发。旧票据不能跨会话使用。
5. 退出时先注销通知，再以 F006 释放变量句柄。故障时由 SDK 关闭连接。状态中保留可用的 ADS 原始码，例如 0710H 为符号缺失，0711H 为符号版本不一致，0704H 为设备拒绝访问。

## 4. 本地复验

[厂商服务端交叉验证](../../../tests/SharpHMI/IntegrationTests/CrossCheck/)覆盖符号、单读写和通知。若整个 F080 返回 `0x701`（服务不支持），当前会话改用 F005 按句柄逐项读取，重新连接后再次判断。单读增加往返次数，需要按现场点数检查超时预算。权限拒绝、超时、子项错误不会触发切换。成功批读另由 Beckhoff 批读客户端反查项目夹具。

在项目根目录用 PowerShell 执行定向检查。首次还原需已有授权的官方 NuGet 源或完整的本地缓存。

~~~powershell
. ./scripts/SharpHMI/sharphmi-env.ps1
dotnet run --project tests/SharpHMI/IntegrationTests/TwinCatAds/TwinCatAdsTests.csproj -c Release
~~~

[测试入口](../../../tests/SharpHMI/IntegrationTests/TwinCatAds/Program.cs)覆盖固定向量、错误隔离、批量拆分、通知、队列溢出、无效句柄、符号变更、写入拒绝和丢应答。回环模拟器独立编码 AMS 帧，没有调用被测插件的编解码器。丢应答场景验证设备只写一次，重新读取为 855，客户端在失去应答时保留未知结果。

验证范围为本机 SDK 与独立模拟器互操作。现场 Router 版本、Secure ADS、特定固件的权限与符号布局、网络抖动、规模及性能需要在获准使用的目标设备复验。
