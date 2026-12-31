# SharpHMI 类库使用手册

[双罐验收说明](../../../examples/SharpHMI/README.md) · [通用 Modbus](sharphmi-modbus.md) · [触屏与图形](sharphmi-elements.md) · [生产管理](sharphmi-production.md) · [示例构建与运行](../../../README.md#运行双罐和七站示例)

## 1. 打开示例

首次克隆后，先按[示例构建步骤](../../../README.md#运行双罐和七站示例)生成 `tests/.build/sharphmi/demo/Mugu.SharpHMI.TankDemo.exe`。运行需要 Windows 和 .NET 10 Desktop Runtime，同目录保留依赖。开发时可打开[解决方案](../../../src/SharpHMI/SharpHMI.slnx)，选择 TankDemo。启动时两个端口均由系统分配，仅监听 127.0.0.1。该程序会写入它自己启动的模拟从站。

[QuickStart](../../../examples/SharpHMI/QuickStart/App.xaml) 只包含 XAML。其离线版本为 `tests/.build/sharphmi/quickstart/QuickStart.exe`。它使用内存驱动，可以脱离 TCP 运行。双罐示例另用 C# 管理测试设备、演示身份、导航和验证，页面命令与读取仍走相同的库。

## 2. 构建和打包

在仓库根目录运行。首次缺依赖时，省略 `-Offline` 使用已授权的 NuGet 官方源。脚本在当前进程内配置项目缓存，不增加系统级源。已有本地包和依赖后可断网完成以下步骤。

~~~powershell
./scripts/SharpHMI/build-sharphmi.ps1 -Offline -Pack -Consumer
./scripts/SharpHMI/test-sharphmi.ps1 -Area Demo -Offline
~~~

- 应用使用 `net10.0-windows` 和 `UseWPF=true`，通过 NuGet 安装 [Mugu.SharpHMI.Wpf](https://www.nuget.org/packages/Mugu.SharpHMI.Wpf/1.0.0-preview.3) 即可获得基础功能。所有模块统一为 `1.0.0-preview.3`，详见[包清单与部署](../../wiki/deployment.md)。打包输出位于 `tests/.build/sharphmi/feed/`。
- 参考[驱动包列表](../README.md)按需引用同版本包。包内 `buildTransitive` 目标将清单放入发布目录的 `HmiPlugins`，入口 DLL 由应用的依赖图加载。应用不必手动注册这些驱动。升级或移除包后使用新的发布目录，避免旧清单残留。分发时保留第三方许可和依赖通知。
- [七站综合验收](../../../examples/SharpHMI/ProtocolDemo/README.md)在同一 App.xaml 声明七台设备并按逻辑点名计算。运行 `./scripts/SharpHMI/test-sharphmi.ps1 -Area ProtocolDemo -Offline` 连续验证正常启动、异常断线、配方分项和重启锁定。
- 需要生产界面时另引用 `Mugu.SharpHMI.Production.Wpf` 和 `Mugu.SharpHMI.Storage.Sqlite`。前者包含服务与面板，后者使用 Windows 的 `winsqlite3.dll`。核心层和插件不依赖 IDE、SharpPLC 运行时或模拟器。
- `-Consumer` 从新缓存还原[最小宿主](../../../examples/SharpHMI/QuickStart/QuickStart.csproj)，检查依赖均为包，实际打开和关闭窗口。另在[独立消费工程](../../../tests/SharpHMI/PluginTests/PackageConsumer/)检查五个包的六个驱动入口各有唯一提供者。
- 改动包后对外发布应递增版本，替换离线源中同版本文件不会刷新已有的 NuGet 缓存。

## 3. 页面只声明点位

[双罐应用级定义](../../../examples/SharpHMI/TankDemo/App.xaml)包含全局设备、点表、计算、动作、键盘、告警与配方。示例的 0 端口由宿主在启动前替换，业务应用须指定实际端口。读写 API 使用 `xmlns:h="urn:mugu:sharphmi"`。

~~~xml
<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:h="urn:mugu:sharphmi">
    <TextBlock Text="{h:Tr Overview}"/>
    <TextBlock Text="{h:Connection PLC_B}"/>
    <ProgressBar Value="{h:Read Calc.BPercent, Field=Value}"
                 IsEnabled="{h:Read Calc.BPercent, Field=IsGood}"/>
    <TextBlock Text="{h:Read Calc.BPercent}"/>
    <TextBox Name="Draft" h:Keyboard.Layout="Decimal"/>
    <Button Content="预览并写入" Command="{h:Invoke ApplyHighLimit}"
            CommandParameter="{Binding ElementName=Draft, Path=Text}"/>
    <Button Content="消音" Command="{h:Set PLC_B.MuteRequest}"/>
    <Button Content="解除" Command="{h:Reset PLC_B.MuteRequest}"/>
    <TextBlock Text="{h:WriteResult PLC_B.HighLimit}"/>
</StackPanel>
~~~

- `Read` 默认输出格式化文本。失效时文本为横线。数值属性需要同时绑定质量或显示失效标记。可选 `Field` 为 `Value`、`Text`、`IsGood`、`Time`、`Error`、`Quality`、`NativeStatus`、`SourceUtc`、`ServerUtc`、`HasGap`。连接状态不会替代点位质量。坏点可保留末值，不能用于确认写入或告警恢复。
- 新协议使用点位 `Address` 和设备、点位两级 `h:Option`，不要混填 Modbus 的 `Area`、`Offset`、`UnitId` 等字段。S7、三菱、FINS 在应用级显式指定 Host 与 Port，ADS 用 NetId 和 AmsPort，UA 用 EndpointUrl。多站使用完整的 `设备名.点名`。确认前检查设备本地映射，禁止在已知物理重叠区重复声明写入。不同协议、网关和别名指向同一硬件的情形由工程侧指定唯一写入方。
- 翻译表默认读取名为 Words 的[应用资源](../../../examples/SharpHMI/TankDemo/Words.xaml)。修改 `HmiResources.Current.Language` 会更新翻译绑定，依次回退到父文化、默认语言和键名。框架提示和驱动诊断中的部分文本保留原语言。
- 普通原生输入框由全局软键盘自动适配。`Done` 只提交编辑草稿。命令再次检查目标类型、量程、身份、会话代次、确认有效期及依赖变化。位命令 Set 和 Reset 直接执行，涉及确认的位写请使用声明了 Confirm 的 PointAction。
- 使用核心 API 时先调用 `Preview` 获取票据，再调用 `SubmitAsync`。发送后丢失应答会锁定该目标，读取新样本、独立核对后调用 `Reconcile`。只写命令须另行取得独立反馈并使用 `ReconcileWriteOnly`。基础内存模式不持久化，启用生产模块后通过审计恢复未决请求。
- 基础模式默认只有声明可写的设备和点可通过命令写入。需要角色控制和持久审计时启用生产服务或通过 `HmiResources.Configure` 提供宿主的 `IWritePolicy`。生产模块已安装自己的策略，避免两份策略互相覆盖。

## 4. 声明生产组件

把 `h:ProductionResources` 放在 `h:HmiResources` 后面，作为同一个应用的第二个合并字典。可复用[双罐示例的实际 XAML](../../../examples/SharpHMI/TankDemo/App.xaml)。`SqliteFactory` 接受数据库路径，`LimitAlarm` 声明触发、恢复及通信规则，`RecipeSchema` 引用动作 ID，`RecipeParameter` 声明工程量范围。窗口可直接绑定会话。

~~~xml
<TabControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:h="urn:mugu:sharphmi">
    <TabItem Header="账户"><h:UserPanel Session="{h:ProductionSession}"/></TabItem>
    <TabItem Header="配方"><h:RecipePanel Session="{h:ProductionSession}"/></TabItem>
    <TabItem Header="告警"><h:AlarmPanel Session="{h:ProductionSession}"/></TabItem>
    <TabItem Header="记录"><h:RecordsPanel Session="{h:ProductionSession}"/></TabItem>
</TabControl>
~~~

全新本地用户库可通过用户面板初始化首位管理员，需在交接给操作员前由部署人员完成。真实机器的身份、联锁、写权限、地址与采纳反馈由项目明确配置。只有 PLC 提供暂存、采纳和结果查询契约时，才应实现 `IDeviceCommit` 并启用整站切换。

## 5. 扩展与部署

- [公共驱动接口](../../../src/SharpHMI/Abstractions/Drivers.cs)将读取和写入约束在每站实例。新协议实现 `IDriverProvider` 和 `IPointDriver`。[函数与操作接口](../../../src/SharpHMI/Abstractions/Points.cs)分别定义纯计算和候选值生成。函数提供 ID 和参数数目。命令候选值仍经核心校验，运算插件不接触协议连接。
- 内置程序集由[内嵌清单](../../../src/SharpHMI/Wpf/builtins.json)加载。可将受信的插件程序集和对应 `*.hmi.json` 放入宿主输出下的 `HmiPlugins` 目录。示例见[独立插件](../../../tests/SharpHMI/PluginTests/TestPlugin/OtherProvider.cs)。每份清单的 `Requires` 列出依赖插件的 ID。依赖库需要能由宿主加载，不支持任意目录依赖自动解析或进程级隔离。

~~~json
{"Id":"custom","Contract":1,"Assembly":"Mugu.SharpHMI.TestPlugin.dll","Requires":[]}
~~~

- 服务按应用作用域注册。缺失依赖、循环、重名、无效配置或插件构造失败会阻止相应宿主启动。运行期间通信错误、计算错误和视图订阅异常按站点或依赖分支处理。新驱动可实现[详细采集与写入证据](../../../src/SharpHMI/Abstractions/DriverSamples.cs)。以 `Epoch` 标识连接代次，以 `Sequence` 保证批次递增。来自源端的时间仅作诊断，时效与采样偏差使用本机单调时钟。
- 订阅增量只刷新涉及的点。保活不给点续期。引擎按最短有效期的一半安排基线刷新，配置时需为轮询、链路和全量刷新留出余量。检测到通知丢失会发布坏质量和 `HasGap`，生产模块按站记录缺口。变化合并或丢失后无法还原每个短脉冲，关键事件应由设备端锁存。
- 提交回执 `WriteReceipt` 提供请求号、阶段、代次、耗时、驱动、质量和原生状态。回读一致表示应答后同代独立读到相同数值。写后只有应答且回读失败为 Acknowledged。未知请求在当前目标阻止新写，不能用重复提交验证。更改地址、单位或逻辑类型时先核查历史未决操作并提高配方修订号，重新审核后再发布。
- 升级时先保存版本清单、应用输出及停机备份的 data 目录。库会拒绝高于当前支持版本的数据库。需要回退时恢复匹配的程序和数据副本，先核对现场未决动作。数据库回退不会撤销任何 PLC 写操作。
- 依赖清单包括 Microsoft.Extensions.DependencyInjection、Microsoft.Extensions.Logging、System.IO.Ports 10.0.0、ZXing.Net 0.16.11 和 ToolGood.Words.Pinyin 3.1.0.4。后两项的许可随插件包和示例输出提供。
