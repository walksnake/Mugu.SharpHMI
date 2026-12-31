# 配方发布、下发与核对

[SharpHMI Wiki](README.md)　/　13

一张配方可能涉及多个物理目标。确认下发之前先看版本和编码值，之后逐项检查回执。以下两个练习分别使用[双罐](../../examples/SharpHMI/README.md)和[七站](../../examples/SharpHMI/ProtocolDemo/README.md)，请按页面名称选择对应程序。

## 定义字段并复用已有动作

在 `App.xaml` 中将以下片段放入已有的 `ProductionResources`。双罐已登记 `Speed` 和 `ApplyHighLimit`，直接阅读其[原始配置](../../examples/SharpHMI/TankDemo/App.xaml)即可，不要重复添加同名定义。

~~~xml
<h:ProductionResources.Recipes>
    <h:RecipeSchema Id="DualTank">
        <h:RecipeParameter Id="Speed" Label="A 站泵速" Unit="%"
            ApplyAction="Speed" Maximum="100"/>
        <h:RecipeParameter Id="BHigh" Label="B 罐上限" Unit="%"
            ApplyAction="ApplyHighLimit" Minimum="1" Maximum="100" DecimalPlaces="1"/>
    </h:RecipeSchema>
</h:ProductionResources.Recipes>
~~~

窗口中可用 `<h:RecipePanel Session="{h:ProductionSession}"/>` 显示已有定义。字段记录的是工程值，目标和最终编码由动作生成。对应动作缺失会在生产模块初始化时被拒绝。

| 项目 | 例子 | 变化时如何处理 |
| --- | --- | --- |
| 定义 `Id` 与 `Revision` | `DualTank`，默认修订号 1 | 字段语义、目标、倍率发生变化时，重新审核映射并更新修订号 |
| 字段 `Id` | `BHigh` | 在配方内标识这个工程参数 |
| 写动作 | `ApplyHighLimit` | 复用同一套单位换算、预览和授权 |
| 已发布版本 | 同一配方的第 1、2 版 | 旧版恢复为新草稿，保留过去版本 |
| 执行号与请求号 | 一次下发和它的分项请求 | 排障时用编号关联版本、操作员和分项结果 |

## 练习一　发布一个单参数版本

1. 在双罐“配方管理”选择 `TankLimits`。用有编辑权限的账号设置名称和上限 `85.5`，保存草稿。
2. 检查 B 站当前上限。仅保存或发布版本，都不应改变设备读数。
3. 选中刚发布的版本并预览，检查实际目标 `PLC_B.HighLimit`、工程值 `85.5%` 和编码值 `855`。如果预览不符，取消并检查动作。
4. 确认一次，查看该字段回执和有效上限。输入 `85.55` 或 `101` 应在校验阶段被拒绝。
5. 选取旧版本，使用“还原至草稿”，检查旧版本的参数仍可查，新草稿可独立编辑。

配方服务的预览仅可使用一次，超过 **2 分钟**、身份改变或目标快照变化时需重做。普通点位写票据的有效期为 **60 秒**，两者由不同服务检查。参见[配方服务](../../src/SharpHMI/Production/RecipeService.cs)与[点位写入](writes.md)。

## 练习二　第二站丢应答

在七站示例选择“配方丢应答试验”，核对预览中的三个编码值 `860`、`870`、`880` 后确认。程序会让第二站丢弃应答。检查每一行，特别留意第三站是否发送。

| 站点 | 预期状态 | 含义 |
| --- | --- | --- |
| A 罐 S7 | `Readback` | 第一项已写入并读回 860，保留结果 |
| B 罐 FINS | `Unknown` | 客户端没有得到确定结果，设备可能已是 870 |
| 三菱 MC | `NotSent` | 执行在第二项后停止，第三项未发送 |

[下发协调器](../../src/SharpHMI/Production/RecipeDispatcher.cs)在发送前保存意图，独立字段按请求号逐项执行。只有 `Readback` 或 `Effective` 才继续。`Acknowledged` 没有一致回读，也不能直接判定整批已完成。

## 已经有未决结果时

1. **核对通信目标。** 恢复目标站，确认收到新样本，核对设备当前值、写计数和原请求号。在诊断入口解除对应的未决锁。核对期间观察写入计数，不能新增写请求。
2. **核对配方记录。** 在双罐配方页可点“核对未决请求”。当前值吻合时记录核对结果。如值不同，保留原未知状态，先核查是否发生重启、其他写入或工艺变化。
3. **审阅差异。** 普通独立字段可由有权限的工程师对新鲜且未再次变化的证据确认差异，记录为 `ReviewedDifference`。它保留原结果未知的事实。不要把差异确认写成历史成功。
4. **决定下一次操作。** 若仍需下发，重新选择版本和预览，核查每个目标当前值。首次操作不会自动补发或回滚。

示例重启时模拟设备会恢复初始值，SQLite 中的未决请求却可能仍在。需要区分“现在看到什么”和“上次请求是否真的生效”。

## 整站同时切换的条件

当工艺要求整组参数同时采纳时，可在配方定义启用 `AtomicPerStation`，前提是宿主提供 [IDeviceCommit](../../src/SharpHMI/Production.Abstractions/Recipes.cs)。设备必须支持按请求号暂存验证、提交和查询。没有对应能力会拒绝预览。整站模式要求设备确认 `Effective`，跨站之间仍没有统一的事务保证。

---

[上一页 · 账户、告警与历史记录](production.md)　｜　[下一页 · 开发和加载驱动插件](plugins.md)
