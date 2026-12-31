# 账户、告警与历史记录

[SharpHMI Wiki](README.md)　/　12

若只要读写液位，可以停留在基础 WPF 模块。需要区分观察员和操作员、保留操作记录或追踪告警时，再接入生产模块。下面用双罐 B 站上限演示一次完整的告警生命周期。

## 1. 接入会话和存储

在 [WPF 工程](project.md) 的 `ItemGroup` 中按相同版本增加以下 NuGet 包，然后用[同一包源](deployment.md)还原。

~~~xml
<PackageReference Include="Mugu.SharpHMI.Production.Wpf" Version="1.0.0-preview.3" />
<PackageReference Include="Mugu.SharpHMI.Storage.Sqlite" Version="1.0.0-preview.3" />
~~~

在 `App.xaml` 根节点补充 `xmlns:s="clr-namespace:Mugu.SharpHMI.Production;assembly=Mugu.SharpHMI.Storage.Sqlite"`。将下面的资源放在 `HmiResources` 后面，与其同属 `MergedDictionaries`。片段依赖[双罐点表](points.md)，单罐工程需先换成已有点和阈值。

~~~xml
<h:ProductionResources>
    <h:ProductionResources.Store>
        <s:SqliteFactory FileName="data/tanks.db"/>
    </h:ProductionResources.Store>
    <h:ProductionResources.Alarms>
        <h:LimitAlarm Id="TankBHigh" Group="Tanks" Device="PLC_B" Point="Calc.BPercent"
            HighPoint="Calc.BHighPercent" Deadband="2" OnDelayMs="2000"
            OffDelayMs="1000" MessageKey="TankBHigh"/>
        <h:LimitAlarm Id="PLC_BLink" Group="Tanks" Device="PLC_B"
            Connection="True" OnDelayMs="1000" Severity="Warning" MessageKey="Link"/>
    </h:ProductionResources.Alarms>
</h:ProductionResources>
~~~

在窗口中放置面板。以下片段使用同一个应用会话，不需要为每个页面建立独立存储。

~~~xml
<TabControl>
    <TabItem Header="用户"><h:UserPanel Session="{h:ProductionSession}"/></TabItem>
    <TabItem Header="告警"><h:AlarmPanel Session="{h:ProductionSession}"/></TabItem>
    <TabItem Header="记录"><h:RecordsPanel Session="{h:ProductionSession}"/></TabItem>
</TabControl>
~~~

[生产资源](../../src/SharpHMI/Production.Wpf/ProductionResources.cs)在引擎初始化之前打开存储、注册规则和写入策略。生产存储缺失或同时注册另一个 `IWritePolicy` 会阻止启动。SQLite 实现依赖 Windows 的 `winsqlite3.dll`，运行目录必须能创建和更新数据库。

## 2. 区分角色

新项目的空账户库由部署人员建立首位管理员，再按岗位创建账户。双罐演示使用隔离的演示身份，正式应用不要复制演示自动登录逻辑。可用[账户接口](../../src/SharpHMI/Production.Abstractions/Production.cs)接入宿主身份。

| 角色 | 典型能力 | 建议验证 |
| --- | --- | --- |
| 观察员 | 查看数据、告警和已发布版本 | 查看液位，确认写入被拒绝 |
| 操作员 | 已发布配方下发、设备操作、告警确认 | 可以确认事件，不能修改配方定义 |
| 工程师 | 编辑、发布或还原配方，确认普通参数的核对差异 | 还原旧版后应产生草稿 |
| 管理员 | 账户与角色管理及上述能力 | 建立不同角色后退出，分别登录复核 |

应用仍能通过范围和只读策略进一步限制操作。按钮可用性是界面提示，发送前还要通过核心授权检查。

## 3. 验证一次超限和恢复

在双罐示例确认已生效的 B 上限为 **85.5%**。触发“超限”，观察告警条和事件页。规则以实际采样为依据，延时到达后的下一帧才可能改变状态。

| 条件或动作 | 预期结果 |
| --- | --- |
| 液位连续达到或超过 85.5% 达 2 秒 | 新建高液位告警，初次触发时间与事件号可查 |
| 点消音 | 设备收到消音请求，观察独立的消音反馈。事件仍待确认 |
| 选中事件并确认 | 记录确认人和时间。液位仍高时事件仍活动 |
| 液位回到 84% | 尚未越过 2 个百分点的恢复死区，原事件保持 |
| 液位持续不高于 83.5% 达 1 秒 | 记录恢复。若未确认，事件仍可在待确认列表中找到 |
| 在高液位活动期间断开 B 站 | 原事件来源变为未知，连接规则独立评估。断线不代表恢复 |

“恢复正常”可以直接让模拟罐回到正常值。表中的 84% 是解释死区的边界示例。改变有效上限会重置未完成的延时，修改配方草稿不会改变阈值。参考[告警评估代码](../../src/SharpHMI/Production/AlarmService.cs)。

## 4. 决定要保留多久

`ProductionOptions` 默认启用 `PersistTelemetry`，采样间隔 1 秒，保留 30 天且最多 50 万行。行数按单点计。若 20 个数值点每秒各保存一行，50 万行约覆盖 25,000 秒，即 **6 小时 56 分 40 秒**。这是按连续保存估算的容量，实际还受缺样和清理时机影响。

- 双罐数据在程序旁的 `data/tanks.db`，报表位于 `data/reports/`。数值历史用 `null` 表示缺样，字符串批号不作为数值样本保存。
- 只做实时告警时可参考[输送线配置](../../examples/SharpHMI/PointDemo/App.xaml.cs)关闭 `PersistTelemetry`。关闭后不加载上次活动事件，也不新增告警流水和采样。账户、命令审计和人工确认记录仍使用存储。
- 存储出现写入异常时，检查程序目录权限、剩余空间和日志。需要审计的操作可能被阻止。备份和升级请按[部署步骤](deployment.md)先关闭应用。

详细权限、历史查询和故障字典参见[生产管理手册](../SharpHMI/reference/sharphmi-production.md)。

---

[上一页 · TwinCAT ADS 与 OPC UA](symbols.md)　｜　[下一页 · 配方发布、下发与核对](recipes.md)
