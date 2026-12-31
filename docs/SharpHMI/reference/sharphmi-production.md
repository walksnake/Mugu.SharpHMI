# SharpHMI 生产管理使用说明

[类库手册](sharphmi.md) · [应用资源接入](../../../src/SharpHMI/Production.Wpf/ProductionResources.cs) · [示例定义](../../../examples/SharpHMI/TankDemo/App.xaml) · [九页验收步骤](../../../examples/SharpHMI/README.md)

## 1. 接入方式

生产服务由应用创建一次，配方、告警、历史、审计和用户界面共享这一个实例。宿主继续持有自己的通信引擎。切页无需重新连接设备。

| 引用 | 用途 |
|---|---|
| `Mugu.SharpHMI.Production.Abstractions` | 定义设备动作、原子提交、身份源和存储接口 |
| `Mugu.SharpHMI.Production` | 管理应用会话、告警、配方和记录 |
| `Mugu.SharpHMI.Storage.Sqlite` | 通过 Windows 系统目录的 `winsqlite3.dll` 操作本机 SQLite 文件 |
| `Mugu.SharpHMI.Production.Wpf` | 提供五个可复用页面或组件，引用生产服务与触屏输入包 |

选用内置页面和 SQLite 时，宿主直接引用后两个项目即可。生产相关类型使用 `Mugu.SharpHMI.Production` 和 `Mugu.SharpHMI.Production.Wpf` 命名空间。把会话暴露为宿主视图模型的 `Session` 属性，`English` 为布尔值。以下 XAML 一次只显示一个生产页面及共用告警条。

~~~xml
<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
      xmlns:h="urn:mugu:sharphmi">
    <Grid.RowDefinitions>
        <RowDefinition Height="Auto"/>
        <RowDefinition Height="*"/>
    </Grid.RowDefinitions>
    <h:AlarmBanner Session="{Binding Session}" English="{Binding English}"/>
    <TabControl Grid.Row="1">
        <TabItem Header="配方">
            <h:RecipePanel Session="{Binding Session}" English="{Binding English}"/>
        </TabItem>
        <TabItem Header="告警">
            <h:AlarmPanel Session="{Binding Session}" English="{Binding English}"/>
        </TabItem>
        <TabItem Header="记录">
            <h:RecordsPanel Session="{Binding Session}" English="{Binding English}"/>
        </TabItem>
        <TabItem Header="用户">
            <h:UserPanel Session="{Binding Session}" English="{Binding English}"/>
        </TabItem>
    </TabControl>
</Grid>
~~~

宿主集成流程见 [ProductionResources](../../../src/SharpHMI/Production.Wpf/ProductionResources.cs)。

1. 创建 `ProductionSession(store, actions, options)`。其中 `DeviceActions.Preview` 必须只读，返回点名、原始值、编码值和会话代次。`WriteAsync` 复用已有命令队列，在真正发送前再次核对原始值、代次、权限和目标。已有跨站命令不能由页面自己构造。
2. 用 `Recipes.Register` 注册版本化字段定义，可传入跨字段校验函数。用 `Alarms.Register` 注册规则，`AddFault` 增补故障码字典。也可以直接在 [App.xaml](../../../examples/SharpHMI/TankDemo/App.xaml) 中声明配方和告警，示例账户仅由双罐宿主创建。
3. 接收采样事件，在同一条有序消费队列中调用 `Session.Update(points, connected)`。传入当前完整点表，质量失效的值为 `null`，连接状态独立传入。断线也要发布帧。延时时间到达后的第一帧才会触发状态变化。采样延迟与积压会影响实际响应时间。
4. 将宿主身份接入 `ProductionOptions.Users` 或使用本地用户目录。正式项目首次启用空的本地账户库时，由唯一宿主调用 `InitializeAdministrator(name, password)` 建立管理员，已有账户时此操作会被拒绝。用 `Login` 和 `Logout` 切换账户。页面可用性读取 `CanWrite`，实际写入前再调用 `EnsureWrite`，同时接入宿主自己的点位权限与审计策略。
5. 应用退出前停止采样并等待已排队工作处理完毕，再调用 `Dispose` 关闭数据库。服务不会另启进程。

只需实时告警时，创建会话可传入 `new ProductionOptions { PersistTelemetry = false }`。此时不加载上次运行的活动事件，不写告警事件、状态流水或采样，也不清理旧采样。账户、命令审计和人工确认日志仍写入存储。默认值为 `true`。此开关不改变已有数据的查询权限。用法见[输送线示例](../../../examples/SharpHMI/PointDemo/App.xaml.cs)。

## 2. 双罐示例验收

### 身份与权限

第一次在空库调用演示初始化会建立下列账户。示例启动时尝试使用演示管理员登录。修改其密码后，下一次启动须在用户页用修改后的密码登录。正式工程不要调用演示初始化或自动登录。

| 演示账户 | 演示密码 | 能力 |
|---|---|---|
| `viewer` | `1111` | 查看版本、告警、采样和故障字典 |
| `operator` | `1234` | 在观察员权限上增加写入、确认告警、预览和下发已发布版本、查询审计及导出报表 |
| 工程师 | 管理员创建 | 在操作员权限上增加修改草稿、发布与还原版本、确认普通参数核对差异、浏览受限数据表 |
| `admin` | `123456` | 全部功能和账户管理。不能停用或降级自己 |

新账户需输入密码。已存在的账户留空新密码则仅更新启用状态和角色。凭据存储使用每个密码独立的随机盐与 PBKDF2，直接数据库浏览拒绝账户表。示例账号没有企业级账号锁定和密码轮换策略。生产项目可注入 `IUserDirectory` 并在宿主内执行组织要求。

### 配方

1. 选择 `TankLimits`，将 B 罐上限填为 `85.5`。软键盘完成后，保存草稿，再发布版本。此时设备值不应变化。输入 `85.55` 或 `101` 应被拒绝。
2. 选已发布版本，再点“预览差异”。检查设备点 `PLC_B.HighLimit`、目标 `85.5 %` 和发送编码 `855`。预览只针对所选已发布版本。选择旧版本并点“还原至草稿”，需另行发布才能得到新版本。
3. 核对后点击“确认下发”。同一预览只能消费一次，登录状态、原值、代次变化或两分钟超时后需要重新预览。页面显示每站每个字段的结果。协议应答、回读一致、设备已生效分开记录。
4. 选择 `DualTank` 试验 A 站泵速和 B 站上限。示例采用独立参数逐项处理。先在诊断页面让 B 站丢失下一次写响应，再执行下发。A 站已完成的请求保留，B 站结果未知时停止后续请求。不会自动重发或回滚另一站。
5. B 站恢复后先在诊断页选 `PLC_B.HighLimit`，核实当前实际值，明确解除通信层未决锁定。返回配方页点“核对未决请求”。回读一致后解除配方层锁定。若值不一致，工程师可选择对应行并点“确认选中差异”。仅在数据未再次改变且证据未过期时允许解除，保留原结果未知并记入审计。核对本身不补发任何命令。

要求整站同步生效的配方必须指定 `AtomicPerStation`，并注入 `IDeviceCommit`。设备插件依次执行暂存及校验、按请求号提交、按原请求号查询实际结果。缺少此能力的站点拒绝预览。跨站没有统一的分布式提交保证。

### 告警

当实际 B 罐上限为 85.5% 时，连续采样达到或超过该值 2 秒后产生事件。回落至 83.5% 或以下持续 1 秒后恢复。改变已生效的上限会重置未完成的计时。配方草稿与网络应答均不改变阈值。

- 打开告警页选中事件再确认。活动事件仍显示，直到采样满足恢复条件。若先恢复，未确认事件仍留在活动与待确认列表，再次触发产生独立编号。
- 消音控制设备声音请求与反馈。确认只改变人员确认状态。连接故障另建事件，原高液位告警显示“来源未知”。重启后等待新样本再核对，历史页可以按站点、级别和时间分页查询。
- 设备故障码可用 `AlarmRule.FaultCode` 定义相等条件。通用阈值、故障码、连接规则只处理宿主已观察到的采样。短于轮询周期的事件需要设备侧锁存或事件队列。

### 记录、审计与存储

- 示例将数据库存入示例目录内的 `data/tanks.db`，报表写入 `data/reports/`。记录页可查询操作日志、按点位分页读取样本、按时段统计、导出 UTF-8 CSV、按关键词查询故障码、只读浏览报表和业务表。浏览器只开放配置目录内的普通报表和预选表。
- 采样默认每秒保存一次，保留 30 天且最多 50 万行，约每 60 个采样批次清理一次。无效样本按缺口处理。可通过 `ProductionOptions` 调整。保留数量按单点行统计，实际可回溯时间取决于点数与采样频率。当前汇总基于时段内全部样本，较大数据库应由宿主异步查询或替换存储实现。
- 审计和业务状态变化在同一个本地短事务中提交。下发先记录发送意图再执行设备请求，网络等待不占有数据库事务。故障或意外退出后从未决记录重新核对。实时告警仍在内存评估，存储失败时保留至多 512 个待写告警状态、拒绝需要审计的操作，恢复时追加缺口标记。若应用在缓存未落盘期间退出，不能恢复未持久化的事件。
- 首次部署使用单进程独占的本地数据库。更新程序前关闭宿主并一同备份程序、配置和数据库。启动遇到旧版数据库时生成 `.bak` 副本再迁移，失败时回滚事务。高于当前格式的库拒绝打开。若需回退，请退出应用，恢复匹配版本的程序与数据库，核对已发请求后再允许新操作。本地恢复不能撤销设备动作。

## 3. 定向复验

项目根目录使用 PowerShell 执行下列命令。

~~~powershell
. ./scripts/SharpHMI/sharphmi-env.ps1
dotnet run --project tests/SharpHMI/IntegrationTests/Production/ProductionTests.csproj -c Release
~~~

覆盖真实文件数据库、权限、审计、回滚、模拟存储失败、告警延时与重启、并发编辑、原子能力替身、分站部分成功、发送意图中断及 WPF 页面。隐藏窗口使用程序化点击，实际屏幕、输入法、厂商 PLC 采纳协议及现场断电恢复仍需在目标设备验证。
