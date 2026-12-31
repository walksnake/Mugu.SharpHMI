# 声明式点位操作

[独立输送线示例](../../../examples/SharpHMI/PointDemo/Panel.xaml)只使用内存站。仓库根目录运行 `dotnet run --project examples/SharpHMI/PointDemo -c Release`，首次在登录页创建本机管理员。验证模式追加 `-- --verify`，使用隔离账户自动验证联动、切换、分组、点动和实时告警。

1. 在 App.xaml 先合并 HmiResources，再按需合并 ProductionResources。在 `base.OnStartup` 前通过 `host.Catalog.Add` 加载 PointDefinition，调用 `host.Install` 安装设备。只有 AllowWrites、Command 和登记动作同时具备才允许写入。指定核准地址子集时设备必须只读。
2. 每条 ActionRule 对应 Scope 与 Kind 组合。用 `ScopeRoles` 把作用域映射到最低角色。受管点拒绝动态 Set 和 Reset。非界面调用先通过 `engine.ActionId` 解析动作，再预览及提交。点动用 `host.Jog.BeginActionAsync` 和同一按压号的 End。
3. 页面声明 `h:Point.Key`、`h:Point.Action`，可在容器设置 `h:Point.Scope`。Edit 在原框内编辑，Toggle 反转当前布尔值，Jog 按住置位并配对释放，Select 绑定 GroupButton。附加 `h:Press.Delay` 设置按住毫秒数。选中态只跟随采样。
4. 把 `h:InlineNumberPad` 放在主画布最后一层，与输入框同窗口并覆盖全部交互区域。用 Accent 指定确认键颜色。Enter 显式提交工程值，失焦、外部点击或 Esc 取消。Min、Max 约束工程值，Factor 为写入倍率，Divisor 为显示除数。屏幕反馈可绑定 `{h:Read Line.Speed, Field=ValidValue}`。
5. 生产宿主通过 `State.Register` 在建站后追加布尔告警。实时模式用 AlarmPanel.ActiveOnly 和 SessionState，操作审计用 RecordsPanel.OperationsOnly。需要停用遥测持久化时单独设 `PersistTelemetry=false`。PointMonitor.Sections 可指定各站标题、背景和顺序。

## 只读站与诊断

用 `VerifiedStation.CreateReadOnly` 校验必需选项和显式地址字典。将同一份 `Addresses` 传给 `host.Install` 与 `module.State.Register`，普通点按本站短名、告警按规则 ID 匹配。空表表示全部未核准，缺表或空地址报错。驱动及协议选项仍由宿主和插件决定。

- `host.AddressOf(point)` 返回原始地址和实际装载地址。PointMonitor、控件默认提示和告警消息显示异址，未装载的普通点保留卡片。搜索支持逻辑键和装载地址。
- `engine.PendingWrites` 是采样时刻的在途目标快照，短命令可能在两帧间结束。回执和操作审计用于核对结果。

## 宿主导航与触屏

- 主路由、注销和关闭先检查 `PageNavigation.TryLeave()`。嵌套 TabControl 设置 `h:PageNavigation.GuardTabs="True"` 保护标签头和键盘操作。代码主动切页仍需显式检查。导航 GroupButton 可设 `AllowReselect="True"`，设备模式组沿用默认值。
- `ViewSection.Route` 延迟加载窗口程序集中的相对 XAML 资源。用 `module.Require` 指定最低角色、页面工厂、登录后的重试及拒绝回调。引擎继续独立校验操作。
- 将内容区放入裁剪容器，并将该区专用 TranslateTransform 赋给 `InlineNumberPad.PageOffset`。内容和键盘使用相同逻辑单位，键盘在裁剪容器外。空间不足时上移字段，取消即复位。未指定时保留上下自动定位。
- `host.SwitchLanguage` 更换应用资源层并通知订阅者。生产面板按需设置 `FollowLanguage`。实时列表使用 `module.ActivePanel()`，顶栏使用 `AlarmTicker` 和 `host.StationStatus(id)`，非阻塞提示使用 `OperatorNotice.Show`。
