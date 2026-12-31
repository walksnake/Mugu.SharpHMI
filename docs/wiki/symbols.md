# TwinCAT ADS 与 OPC UA

[SharpHMI Wiki](README.md)　/　11

TwinCAT ADS 通过 PLC 符号定位变量，OPC UA 通过命名空间和 NodeId 定位节点。两者都能先轮询再启用通知或订阅。本页片段放在 `HmiResources.Devices` 内，只读，使用文档示例标识，需替换为已核准的配置才能连接。

## TwinCAT ADS 从符号开始

引用 `Mugu.SharpHMI.TwinCatAds`。实际访问需要工作正常的 AMS Router、目标路由和可访问的 PLC Runtime。七站示例另有回环测试路由，不要求为它配置现场路由。

~~~xml
<h:Device Id="Ads" Driver="TwinCatAds" PollIntervalMs="250" TimeoutMs="3000">
    <h:Device.Options>
        <h:Option Key="NetId" Value="192.0.2.14.1.1"/>
        <h:Option Key="AmsPort" Value="851"/>
        <h:Option Key="Acquisition" Value="Notify"/>
        <h:Option Key="NotificationCycleMs" Value="100"/>
    </h:Device.Options>
    <h:Device.Tags>
        <h:Tag Id="Level" Address="GVL.Level" Type="UInt16"/>
        <h:Tag Id="Batch" Address="GVL.Batch" Type="String" Encoding="UTF-8">
            <h:Tag.Options>
                <h:Option Key="PlcType" Value="STRING"/>
                <h:Option Key="Capacity" Value="32"/>
            </h:Tag.Options>
        </h:Tag>
    </h:Device.Tags>
</h:Device>
~~~

1. 核对 `NetId` 六段标识和目标运行时 `AmsPort`。851 是这里的目标 AMS 端口，不要把 TCP 传输端口 48898 填进来。
2. 初次定位问题可将 `Acquisition` 改成 `Poll`。确认 `GVL.Level` 的 PLC 类型为 `UINT`。即使宽度相同，`INT` 对应的逻辑类型仍是 `Int16`。
3. `STRING(n)` 和 `WSTRING(n)` 当前只读。`Capacity` 写 PLC 声明中的 n，不含终止符。宽字符串使用 UTF-16LE，结构体、指针和未展开的数组不能直接作为标量读取。
4. 轮询正常后再使用 `Notify`。符号布局变化时需要重新解析符号并建立句柄，旧预览不可跨会话提交。

| 诊断现象 | 优先核对 |
| --- | --- |
| 整站连不上 | 路由、目标 Net ID、运行时端口、PLC 状态 |
| 仅个别点返回 `0710H` | 完整符号路径和变量是否导出 |
| `0711H` | 符号版本是否变化，是否需要重新解析 |
| `0704H` | 设备是否允许该访问 |

[ADS 参数和批读限制](../SharpHMI/reference/twincat-ads.md) · [ADS 会话](../../src/SharpHMI/Plugins/TwinCatAds/AdsSession.cs)

## OPC UA 先核对身份，再核对变量

引用 `Mugu.SharpHMI.OpcUa`。下列 `.invalid` 地址只说明配置格式。`CertificateRef`、`TrustListRef` 是本机材料的引用名，示例不会创建对应证书。

~~~xml
<h:Device Id="Ua" Driver="OpcUa" TimeoutMs="8000" PollIntervalMs="200">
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

| 配置 | 应对应的内容 |
| --- | --- |
| `EndpointUrl` | 服务发现返回的准确 UA TCP 端点，包含端口，不含用户信息 |
| `ServerUri` | 服务器应用 URI，区别于节点所属的命名空间 |
| `CertificateRef` | 客户端应用证书。默认提供者从程序目录的 `OpcUaPki/PlantClient/own/` 查找证书与私钥 |
| `TrustListRef` | 服务器信任材料。示例为 `OpcUaPki/PlantServers/` 下的 `trusted` 和 `issuers` |
| `CredentialRef` | 可选的用户身份引用。省略时为匿名用户，仍需应用身份验证。指定后由宿主提供凭据 |
| `NamespaceUri` 和 `Address` | 按命名空间 URI 解析运行时索引，配合 `s=Level` 或 `i=1001` 等标识。不要把 `ns=2` 硬编码进地址 |

本驱动使用 `SignAndEncrypt`。证书未获信任时要核对证书来源、域名、应用 URI 和有效期。不要自动信任被拒绝的证书，也不要把私钥或密码放入示例、诊断或提交。需要自定义凭据源时，在应用启动前注册 [IOpcUaCredentials](../../src/SharpHMI/Plugins/OpcUa/OpcUaCredentials.cs)。

当前支持标量数据访问。若浏览工具能看到变量而程序读不到，检查类型、标量维度、大小写与访问级别。对 `Byte` / `SByte` 使用相应的 `NativeType` 选项，字符串容量用 `MaxBytes`。方法、数组、原生 A&C 和历史服务不在该驱动的范围内。

## 通知与订阅如何验证

- `SamplingMs` 是请求的采样间隔，`PublishingMs` 是请求的发布间隔。服务器可以修订参数，实际值可从 `OpcUaDriver.RevisedSubscription` 查看。
- 监控项队列和本机缓冲都有上限。观察 `HasGap`、`Quality` 和 `NativeStatus`。保活不能给旧值续期，发生无法补齐的缺口后要等新基线。重新读取不能还原其间所有短脉冲。
- 在[七站示例](../../examples/SharpHMI/ProtocolDemo/README.md)点“切换订阅值”，核对显示变化且写计数不变。写入确认仍需应答后的主动读取，不能拿旧通知作为证据。

[OPC UA 部署和信任目录](../SharpHMI/reference/opcua.md) · [订阅实现](../../src/SharpHMI/Plugins/OpcUa/UaChanges.cs)

---

[上一页 · S7、MC、SLMP 与 FINS](plc.md)　｜　[下一页 · 账户、告警与历史记录](production.md)
