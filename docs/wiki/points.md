# 点位、计算与数据质量

[SharpHMI Wiki](README.md)　/　04

先决定点位的名称、单位和有效时间，再写界面。下面用[双罐点表](../../examples/SharpHMI/TankDemo/App.xaml)算一次液位差，解释为什么两个站都在线时差值也可能无效。

## 建一张最小点表

| 逻辑键 | 来源 | 原始样本 | 显示或用途 |
| --- | --- | --- | --- |
| `PLC_A.Level` | 输入寄存器 0 | 72 | 已经是百分数 |
| `PLC_B.Level` | 保持寄存器 0 | 485 | 每单位为 0.1 个百分点 |
| `PLC_B.HighLimit` | 保持寄存器 40 | 800 | 写入范围 10–1000，对应 1%–100% |
| `Calc.BPercent` | B 液位除以 10 | 48.5 | 百分数 |
| `Calc.Delta` | A 液位减 B 百分数 | 23.5 | 单位为百分点，保留正负方向 |

`Device.Id` 区分站，`Tag.Id` 在站内唯一。标识不能为空，不能带首尾空白或 `.`、`,`、`$`。设备名 `Calc` 已保留。多站点名写全路径，只有单站且正确设置 `DefaultDevice` 时才能省略站名。校验见 [HmiSettings](../../src/SharpHMI/Core/HmiSettings.cs)。

下面是双罐 `HmiResources` 下的计算声明。点位、计算点和数字常量通过逗号分隔。

~~~xml
<h:HmiResources.Calculations>
    <h:ComputedTag Id="BPercent" Function="Divide" Args="PLC_B.Level,10" MaxAgeMs="1000"/>
    <h:ComputedTag Id="Delta" Function="Subtract" Args="PLC_A.Level,Calc.BPercent"
        MaxAgeMs="1000" MaxSkewMs="300"/>
    <h:ComputedTag Id="BHighPercent" Function="Divide" Args="PLC_B.HighLimit,10" MaxAgeMs="1000"/>
</h:HmiResources.Calculations>
~~~

`Calc.Delta` 使用已经换算的 B 液位。直接相减会得到 `72 − 485 = −413`，读数虽有数值，单位却不一致。七站示例则先把同为十分位的两个原始值相减，再统一除以 10。

## 参数怎么选

| 配置 | 默认值 | 调整时关注 |
| --- | --- | --- |
| `Device.PollIntervalMs` | 250 | 同站通信耗时、协议批量和共享通道排队 |
| `Device.TimeoutMs` | 1500 | 请求耗时、超时后诊断和驱动的超时管理方式 |
| `Tag.MaxAgeMs` | 3000 | 最久能接受多久以前的样本 |
| `ComputedTag.MaxAgeMs` | 3000 | 所有底层来源中最旧的样本 |
| `ComputedTag.MaxSkewMs` | `int.MaxValue` | 最旧与最新来源之间的时间差，跨站运算建议显式设置 |
| `ComputedTag.Type` | `Decimal` | 函数结果必须能转换为声明的类型 |

假设现在是相对时间 1,000 ms，A 采样于 900 ms，B 采样于 550 ms。两者年龄分别为 100 和 450 ms，都没超过 1,000 ms，但相差 350 ms，超过 `MaxSkewMs="300"`，因此差值应报告“采样偏差过大”。多级计算会把底层的时间范围继续向上传递。

[内置函数](../../src/SharpHMI/Plugins/Operations/Arithmetic.cs)中 `Add`、`Subtract`、`Multiply`、`Divide`、`Min`、`Max` 接收两个参数，`Clamp` 接收值、下限、上限。参数中小数常量使用小数点。`$input` 仅用于动作。参数数量错误、环路或未知点会阻止配置通过，运行时除零则使该计算分支失效。

## 将质量和数值一起显示

把下面的片段放在双罐应用的窗口中，使用 `xmlns:h="urn:mugu:sharphmi"`。解绑数值时要考虑控件可能保留旧图形，因此这里同时显示质量和错误。

~~~xml
<StackPanel>
    <TextBlock Text="{h:Connection PLC_B}"/>
    <TextBlock Text="{h:Read Calc.BPercent}"/>
    <ProgressBar Maximum="100" Value="{h:Read Calc.BPercent, Field=Value}"
        IsEnabled="{h:Read Calc.BPercent, Field=IsGood}"/>
    <TextBlock Text="{h:Read PLC_B.Level, Field=Quality}"/>
    <TextBlock Text="{h:Read Calc.Delta, Field=Error}"/>
</StackPanel>
~~~

| 绑定字段 | 使用方式 |
| --- | --- |
| `Text`、`Value` | 默认文本无效时显示“—”。原始值可能保留上次样本，不能单独据此判断可用性 |
| `ValidValue` | 仅在 `IsGood`、质量为 `Good` 且没有缺口时返回值，否则为 `null` |
| `Quality`、`HasGap` | 分辨 `Good`、`Uncertain`、`Bad` 和通知序列缺口 |
| `Error`、`NativeStatus` | 分别查看框架错误和驱动提供的原生状态，后者可能为空 |
| `Time`、`SourceUtc`、`ServerUtc` | 查看应用样本时间和可选的源端、服务端时间。时效检查使用本机单调时钟 |

## 断线练习

在双罐“通信诊断”中断开 B 站。观察 `PLC_A.Level`、`PLC_B.Level`、`Calc.Delta`。只有依赖 B 的值应失效。恢复 B 站后等待两站样本重新满足年龄和时间差限制。如果 B 已恢复而差值仍无效，先用 `{h:Read Calc.Delta, Field=Error}` 读取错误，再查看两个原始点。

实现依据见[采样结构](../../src/SharpHMI/Abstractions/Points.cs)、[计算计划](../../src/SharpHMI/Core/CalculationPlan.cs)和[视图映射](../../src/SharpHMI/Wpf/ViewRegistry.cs)。

---

[上一页 · 应用启动、采集与关闭](architecture.md)　｜　[下一页 · 写入回执与丢应答处理](writes.md)
