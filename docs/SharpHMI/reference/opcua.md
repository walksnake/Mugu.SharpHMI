# SharpHMI OPC UA 接入与回环验收

[协议设计](../design/symbolic-protocols.md) · [驱动实现](../../../src/SharpHMI/Plugins/OpcUa/) · [混合站示例](../../../examples/SharpHMI/ProtocolDemo/App.xaml) · [独立回环站](../../../tests/SharpHMI/TestFixtures/OpcUa/UaStation.cs) · [专项测试](../../../tests/SharpHMI/IntegrationTests/OpcUa/)

## 1. 范围与最小配置

在已有 SharpHMI 应用中增加 `Mugu.SharpHMI.OpcUa` 包，驱动名为 `OpcUa`。它提供 UA TCP、UA Binary、标量变量的显式读写和数据变更订阅。首次使用按只读配置。下例采用文档地址，替换成实际工程中与证书匹配的服务器地址、实例 URI 和节点标识。

~~~xml
<h:Device Id="Plant" Driver="OpcUa" TimeoutMs="8000" PollIntervalMs="200">
    <h:Device.Options>
        <h:Option Key="EndpointUrl" Value="opc.tcp://ua.example.invalid:4840/Plant"/>
        <h:Option Key="ServerUri" Value="urn:example:server"/>
        <h:Option Key="SecurityMode" Value="SignAndEncrypt"/>
        <h:Option Key="SecurityPolicy" Value="Basic256Sha256"/>
        <h:Option Key="CertificateRef" Value="PlantClient"/>
        <h:Option Key="TrustListRef" Value="PlantServers"/>
        <h:Option Key="Acquisition" Value="Subscribe"/>
        <h:Option Key="PublishingMs" Value="200"/>
        <h:Option Key="SamplingMs" Value="100"/>
    </h:Device.Options>
    <h:Device.Tags>
        <h:Tag Id="Level" Address="s=Level" Type="UInt16" MaxAgeMs="6000">
            <h:Tag.Options>
                <h:Option Key="NamespaceUri" Value="urn:example:plant"/>
            </h:Tag.Options>
        </h:Tag>
    </h:Device.Tags>
</h:Device>
~~~

省略 Host、Port、UnitId、字节序和寄存器参数。在页面中使用 `{h:Read Plant.Level}` 或 `{h:Connection Plant}`。实际节点必须声明命名空间 URI。命名空间索引由每次建立的会话解析。

| 参数 | 约束 |
|---|---|
| `EndpointUrl` | 必填。明确使用 `opc.tcp`、主机和端口。拒绝夹带用户信息、查询串和片段。发现响应必须匹配配置的 URL |
| `ServerUri` | 服务器应用 URI，可选，建议指定。无论是否填写都会检查服务器声明与证书 URI 一致 |
| `SecurityMode`、`SecurityPolicy` | 仅允许 `SignAndEncrypt`。策略默认 `Basic256Sha256`，也可指定 `Aes128_Sha256_RsaOaep` 和 `Aes256_Sha256_RsaPss`。不允许降级 |
| `CertificateRef`、`TrustListRef` | 必填。引用宿主部署的应用证书和服务器信任目录 |
| `CredentialRef` | 省略代表匿名用户。指定后必须由宿主提供用户凭据，失败时不会退回匿名 |
| `Acquisition` | 默认 `Poll`。设为 `Subscribe` 时先建立监控项，再读全量基线 |
| `PublishingMs`、`SamplingMs` | 10 至 60000 毫秒。默认发布周期为设备轮询周期限制在 50 至 1000 毫秒的值，默认采样周期与发布周期相同 |
| `BatchSize` | 单批服务操作数上限，默认 128，范围 1 至 4096。受服务器限额和协商消息大小进一步限制 |
| `QueueSize`、`BufferSize` | 前者是每个监控项的服务端请求队列长度，默认 32，范围 1 至 4096。后者是本机有界发布消息数，默认 256，范围 1 至 16384 |

## 2. 客户端身份与信任

每次建立连接时通过 [IOpcUaCredentials](../../../src/SharpHMI/Plugins/OpcUa/OpcUaCredentials.cs) 解析引用。默认提供者 `DirectoryCredentials` 仅负责匿名用户，要求应用证书已包含 URI、在有效期内并有可用的 RSA 私钥。示例引用对应以下 SDK 目录结构，根目录为 `AppContext.BaseDirectory`。

~~~text
OpcUaPki/
    PlantClient/
        own/
            certs/         客户端应用公钥证书，默认只能有一份 .der
            private/       SDK 目录存储中与公钥匹配的私钥
    PlantServers/
        trusted/certs/     经人工核验的服务器或受信任 CA 证书
        issuers/certs/     补充证书链
        rejected/          未通过校验的证书，禁止自动转入受信任目录
~~~

1. 双方分别验证对方的应用证书。按现场 PKI 流程核验指纹、域名、应用 URI、有效期和授权范围。应用证书不等于用户身份，匿名用户仍需经过加密会话验证。
2. 需要多个应用证书、加密私钥、用户密码或用户 X.509 证书时，在应用组合阶段用 `IServiceCollection.AddSingleton<IOpcUaCredentials, 项目凭据提供者>()` 注册实现。返回 `OpcUaCredentials`，其中 `CertificateDirectory` 指向 `own`，`TrustDirectory` 指向 `trusted` 的父目录。可指定 `CertificateThumbprint`，`PrivateKeyPassword` 使用 UTF-8 字节。
3. 指定 `CredentialRef` 时，提供者返回 `UserName` 与 UTF-8 `Password`，或具有私钥的 `UserCertificate`。提供者管理秘密的来源和有效期。不要把凭据放到点表或诊断字段。
4. 应用只接受指定端点和安全策略。证书更新后必须先由工程人员核验新公钥和信任链。客户端重建时重新加载本地材料。默认实现不会安装系统级证书，也不会自动批准未受信任的证书。

## 3. 类型、状态和写入语义

| 配置 | UA 表示 |
|---|---|
| `Address="i=1001"`、`Address="s=Level"` | 无符号数字或字符串标识。字符串区分大小写。禁止写死 `ns=2` |
| `g=`、`b=` | 标准连字符 GUID 或 Base64 编码的 ByteString 标识 |
| `Bool`、`Int16`、`UInt16`、`Int32`、`UInt32`、`Int64`、`UInt64`、`Float32`、`Float64`、`String` | 分别对应 UA Boolean、同宽同符号整数、Float、Double 和 String。读写都检查精确类型与标量维度 |
| 点位选项 `NativeType="Byte"` 或 `"SByte"` | 分别要求逻辑类型 `UInt16` 或 `Int16`，发送前执行 8 位范围检查 |
| 点位选项 `MaxBytes` | UTF-8 字符串容量，默认 65535，允许 1 至 1048576。不要用寄存器字数表示 UA 字符串容量 |

- 批读同时检查服务响应及逐项状态。原生状态保留十六进制码。Bad、Uncertain、缺失值、溢出和结构变化不会作为正常读数参与计算。来源时间与服务器时间允许缺失，时效使用接收端单调时间。
- `OpcUaDriver.RevisedSubscription` 给出实际发布间隔、保活次数以及每个成功监控项的修订采样间隔和队列长度。未获准的监控项会明确报告。保活不刷新点值，站级采集会定期请求新基线。序列缺失尝试对有限数量的缺口重新发布，无法补齐或本地溢出时先标坏，再读取完整基线。恢复不能重建已经丢失的瞬时状态。
- 写入要求设备 `AllowWrites="True"`、点位 `Access="ReadWrite"` 或 `"WriteOnly"`、宿主授权、原生访问级别与当前用户权限均满足。只写站还需至少一个可读探针。先复核命名空间、原生类型、权限和确认代次，再单次写 Value 属性。
- 已发送后断线或响应无法确认时返回未知，禁止自动补发。成功应答表示 UA 服务受理。`GoodCompletesAsynchronously` 另作异步提示。核对使用同代、应答后发起的 `maxAge=0` 显式读取。回读一致不能证明业务动作已执行，最终效果仍应检查专用 PLC 反馈。
- 仅提供客户端数据访问。服务端夹具单独放在测试工程中。数组、结构、ExtensionObject、方法调用、历史服务、PubSub 与原生 A&C 不在此包的支持范围内。

## 4. 回环验收

在仓库根目录执行本模块的定向检查。

~~~powershell
. ./scripts/SharpHMI/sharphmi-env.ps1
dotnet run --project tests/SharpHMI/IntegrationTests/OpcUa/OpcUaTests.csproj -c Release
~~~

[UaStation](../../../tests/SharpHMI/TestFixtures/OpcUa/UaStation.cs) 通过官方服务器 SDK 建立真实的 UA TCP 安全会话。仅绑定动态 127.0.0.1 端口，启动后核查监听地址。每次启动生成独立的应用证书和初始信任材料，测试结束删除本次创建的临时目录。夹具用户和私钥仅供回环测试，不作为现场配置。

- 真实回环包括加密端点、未受信任证书、证书更新与重新授权、错误和有效用户名、数字与字符串 NodeId、批量拆分、单点故障、写后新读、队列溢出、旧通知隔离、重连和索引 2 变 4。
- 独立固定向量核对 U1 至 U4、各标量和质量位。发送前断线与发送后丢应答采用客户端接口替身，以便精确控制故障边界。
- 当前回环覆盖 `Basic256Sha256` 和自签名应用证书。实际厂商服务器、其他策略、用户证书、现场 CA 和吊销策略、复杂网络拓扑、最大吞吐及跨供应商的重发布行为仍需专项验证。

## 5. 依赖与许可

独立的 [asyncua 复验](../../../tests/SharpHMI/IntegrationTests/CrossCheck/ua_peer.py)覆盖未受信证书拒绝、签名加密、只读限制、写后核对与订阅。退出时的取消请求兼容性仍需复核。

客户端使用 `OPCFoundation.NetStandard.Opc.Ua.Client` 1.5.378.210，独立回环夹具使用同版 Server。所用 Client、Server、Core、Configuration、Security.Certificates、Types 六个包的许可文本相同。随二进制分发保留对应的署名、版权、许可和免责声明。

- [OPC Foundation MIT License 1.00](../../../src/SharpHMI/Plugins/OpcUa/OPCFoundation.LICENSE)，Copyright (c) 2005-2025 OPC Foundation, Inc.
- [BitFaster.Caching 2.6.0 的 MIT 许可](../../../src/SharpHMI/Plugins/OpcUa/BitFaster.Caching.LICENSE)，Copyright (c) 2020 Alex Peck。
- [Newtonsoft.Json 13.0.4 的 MIT 许可](../../../src/SharpHMI/Plugins/OpcUa/Newtonsoft.Json.LICENSE)，Copyright (c) 2007 James Newton-King。
- 本次解析的 Microsoft.Extensions 10.0.16 依赖按 NuGet 元数据采用 MIT。随宿主保留 Microsoft Corporation 的版权、许可和对应第三方声明。
