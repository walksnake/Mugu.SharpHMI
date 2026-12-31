# 输送线的权限、联锁与点动

[SharpHMI Wiki](README.md)　/　07

[PointDemo](../../examples/SharpHMI/PointDemo/) 只有一条内存输送线。适合学习为什么同一个按钮在登录、联锁和通信状态变化后会有不同表现。示例使用本地账户库，不需要连接 PLC。

## 1. 运行并检查操作顺序

已准备好[本地依赖](deployment.md)时，在仓库根目录执行。

~~~powershell
dotnet run --project examples/SharpHMI/PointDemo -c Release
~~~

首次使用时，在“登录”页创建本机管理员并登录。进入“运行”页，按下表观察变化。

| 操作 | 应观察到的状态 | 相关设置 |
| --- | --- | --- |
| 刚进入运行页 | 速度框尚不可编辑 | `Line.Allow` 初值为假 |
| 点“允许调速” | 等反馈变为真后，速度框启用 | `Toggle` 改变布尔值，`Edit` 依赖它 |
| 输入 `80` 并按 Enter | 速度变为 80，实时告警页出现速度偏高 | 操作允许 1–90，告警阈值为 75 |
| 再输入 `91` | 编辑被拒绝，不能把 91 当作反馈 | 动作范围与告警阈值独立 |
| 选择高速，再选择低速 | 模式采样值在 2 和 1 之间变化 | `Choices` 与按钮值对应 |
| 按住点动再松开 | 点动位先置位再释放 | 同一次按压的开始和结束配对 |

## 2. 在宿主登记点位与角色

[App.xaml.cs](../../examples/SharpHMI/PointDemo/App.xaml.cs) 在 `base.OnStartup(e)` 前组装站点。以下是其中的配置片段，需要引用示例中的命名空间，且 `App.xaml` 已合并两份资源。

~~~csharp
var host = HmiResources.Current;
host.Catalog.Add([
    new("Line.Speed", "Speed", "UInt16", true,
        Actions: [new("Run", "Edit", "Line.Allow", Min: 1, Max: 90)]),
    new("Line.Allow", "Allow", "Bool", true, Actions: [new("Run", "Toggle")]),
    new("Line.Mode", "Mode", "UInt16", true,
        Actions: [new("Run", "Select", Choices: [1, 2])], Initial: "1"),
    new("Line.Jog", "Jog", "Bool", true, Actions: [new("Run", "Jog")])
]);
host.Install(new Device { Id = "Line", Driver = "Memory", AllowWrites = true, PollIntervalMs = 60 });
var module = ProductionResources.Current;
module.ScopeRoles.Add("Run", Role.Operator);
~~~

`Run` 是操作范围，最低角色为 `Operator`。启用 `ScopeRoles` 后，每个受管动作都要有相应的权限声明。此片段省略了示例中的存储和告警初始化，完整宿主还需要[配置生产存储](production.md)。

[PointCatalog](../../src/SharpHMI/Core/Configuration/PointCatalog.cs) 同时检查设备允许写入、点位 `Command` 为真、没有冻结、已登记动作。安装后生成的动作名称由范围、动作和完整键组成，例如 `Run:Edit:Line.Speed`。受管点不允许另行增加无约束动作。

## 3. 在页面声明操作用途

以下是 [Panel.xaml](../../examples/SharpHMI/PointDemo/Panel.xaml) 中运行区域的精简组合。根容器传递 `Scope`，控件绑定完整键和动作种类。数字键盘放在最后一层，避免被其他元素盖住。

~~~xml
<Grid h:Point.Scope="Run">
    <StackPanel>
        <TextBox h:Point.Key="Line.Speed" h:Point.Action="Edit" h:Point.Format="F1"/>
        <h:SelectableButton Text="允许调速" h:Point.Key="Line.Allow" h:Point.Action="Toggle"/>
        <h:GroupButton h:Point.Key="Line.Mode" h:Point.Action="Select">
            <h:SelectableButton h:GroupButton.Value="1" Text="低速"/>
            <h:SelectableButton h:GroupButton.Value="2" Text="高速"/>
        </h:GroupButton>
        <Button Content="点动" h:Point.Key="Line.Jog" h:Point.Action="Jog"/>
    </StackPanel>
    <h:InlineNumberPad Accent="#00685F"/>
</Grid>
~~~

`Edit` 的 Enter 会校验并提交，Esc 或取消应丢弃草稿。`Format="F1"` 控制显示小数位。若原始点按十分位保存，则按应用单位设置 `Factor`、`Divisor`，不要又在页面乘一次。`Select` 只接受登记值，界面选中态跟随反馈。

## 4. 处理点动和离开页面

- 使用现有附加属性时，由框架配对按压。自行接入 [JogCoordinator](../../src/SharpHMI/Wpf/JogCoordinator.cs) 时，每次按压使用新的非空标识，松开时把同一标识和目标交给 `End`。不要等 `BeginActionAsync` 整体完成后才发送释放信号。
- 如果按下操作仍在排队，松手可以取消排队。若已发送，框架先处理置位回执。断线或回执未知时必须核对实际反馈，不能假定一次界面松手就代表设备已复位。
- 导航、注销和关闭前调用 `PageNavigation.TryLeave()` 并处理返回值。标签页可启用 `h:PageNavigation.GuardTabs="True"`。程序主动切换时也要走离开检查。

## 5. 从内存演练迁到只读核对

使用 [VerifiedStation](../../src/SharpHMI/Core/Configuration/VerifiedStation.cs) 和已核准的地址字典建立只读站。传入空字典表示没有点获准装载，未核准的点不会自动回退到候选地址。通过 `host.AddressOf` 和点位监控区分声明地址与实际装载地址。

进一步查看[动作与输入参考](../SharpHMI/reference/point-actions.md)。复验内存示例可使用 `dotnet run --project examples/SharpHMI/PointDemo -c Release -- --verify`，验证模式会使用隔离的账户数据。

---

[上一页 · 触屏、图表与多语言](controls.md)　｜　[下一页 · 协议选型与七站验证](protocols.md)
