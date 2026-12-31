# 写入回执与丢应答处理

[SharpHMI Wiki](README.md)　/　05

读数正确只说明读通了。写入还要回答三个问题。请求是否发出？设备是否明确应答？应答之后有没有重新读到预期值？本页用 [TankDemo](../../examples/SharpHMI/README.md) 的 B 罐上限逐项验证。

## 1. 分开绑定草稿、命令和结果

在 `PLC_B` 的 `Device.Tags` 中声明目标。设备本身已开启 `AllowWrites="True"`，本练习只针对双罐模拟站。

~~~xml
<h:Tag Id="HighLimit" Offset="40" Access="ReadWrite" Minimum="10" Maximum="1000"/>
~~~

在 `HmiResources.Actions` 中登记换算。`PointAction` 默认以 `Decimal` 接收输入，操作为 `Write`，默认要求确认。这里的 `Minimum` 和 `Maximum` 约束转换后的原始值。

~~~xml
<h:PointAction Id="ApplyHighLimit" Target="PLC_B.HighLimit" Function="Multiply" Args="$input,10"/>
~~~

窗口片段如下。第一行显示当前读到的上限，最后一行显示目标的最近回执。中间的输入框只承载草稿。

~~~xml
<StackPanel>
    <TextBlock Text="{h:Read Calc.BHighPercent}"/>
    <TextBox Name="LimitDraft" h:Keyboard.Layout="Decimal"/>
    <Button Content="预览并写入" Command="{h:Invoke ApplyHighLimit}"
        CommandParameter="{Binding ElementName=LimitDraft, Path=Text}"/>
    <TextBlock Text="{h:WriteResult PLC_B.HighLimit}"/>
</StackPanel>
~~~

## 2. 确认数字与目标

以原始上限 `800` 为例。输入 `85.5` 后，预览应显示目标 `PLC_B.HighLimit` 和 `800 → 855`。如显示 85 或 8550，先检查换算。输入 `85.55` 会得到不能直接写入整数点的 `855.5`，输入 `101` 会得到超范围的 `1010`。

从代码调用时，`engine.Preview("ApplyHighLimit", 85.5m)` 返回 [WriteTicket](../../src/SharpHMI/Core/WriteTicket.cs)。界面展示 `Target`、`Original` 与 `Value`，再把用户的实际决定传给 `engine.SubmitAsync(ticket, confirmed)`。预览不会发送请求。不要保存票据供下次复用。

[写入协调器](../../src/SharpHMI/Core/WriteCoordinator.cs)在获得站点锁之后还会检查一次。预览超过 60 秒、会话变化、身份变化、相关样本版本变化、同一目标已有后续操作或重新计算结果不同，都可能要求重新预览。预览本身也可能因无权限、只读、目标无效或量程错误而失败，此时尚无写回执。

## 3. 读懂五种写入结果

| `WriteState` | 已知事实 | 接下来做什么 |
| --- | --- | --- |
| `NotSent` | 取消、重复消费、预览失效或发送前检查未通过 | 看 `Detail`，消除原因后重新预览 |
| `Rejected` | 驱动或设备明确拒绝 | 核对功能码、原生状态、权限和目标地址 |
| `Unknown` | 已进入可能发送的阶段，无法判定设备结果 | 保留请求号，核对实际反馈，目标在核对前被锁定 |
| `Acknowledged` | 收到成功应答，但没有得到同代一致回读 | 检查是否为只写点、回读失败或值被其他逻辑改写 |
| `Readback` | 应答后同一代会话的独立读取与候选值一致 | 若业务要求设备已实际执行，继续看独立生效反馈 |

回执中的 `Id`、`Target`、`Generation`、`NativeStatus`、`Detail` 可帮助关联诊断。`PendingWrites` 表示在途请求，`RequiresReview(key)` 表示有结果未知的请求。两者的处置方式不同。

## 4. 在本机复现“写成了，但客户端没收到应答”

1. 启动双罐示例，在总览记下 B 上限和写入计数。若当前已是 85.5%，选另一个有效值。
2. 进入“通信诊断”，点“丢弃下次 B 写应答”。返回总览预览，核对后只确认一次。
3. 观察回执和重新连接后的上限。模拟站可能已采用新值，但客户端仍显示未知。确认 B 站实际写入次数只增加一次。
4. 在诊断页选中 `PLC_B.HighLimit`，查看新样本并核对原始目标。确认依据充分后点“核对选中项”。再次检查写入次数，核对操作本身不发送写请求。
5. 如果请求由配方发起，继续按[配方核对步骤](recipes.md)处理配方记录。

可读点使用 `Reconcile(key, version)`，要求当前有效样本版本与核对时相同。只写点要有独立反馈记录，再使用 `ReconcileWriteOnly(key, evidence)`。基础内存模式的锁随进程结束，生产模块可从存储恢复未决记录。重启后的新读数只能说明当前状态。

## 普通位命令与受管点

`{h:Set PLC_B.MuteRequest}` 和 `{h:Reset PLC_B.MuteRequest}` 用于直接布尔命令，不弹二次确认。需要确认时声明带 `Confirm` 的动作。点动、联锁和受角色限制的点请走[受管动作](operations.md)。观察实际消音状态应读 `PLC_B.Muted`，不能只检查请求线圈。

---

[上一页 · 点位、计算与数据质量](points.md)　｜　[下一页 · 触屏、图表与多语言](controls.md)
