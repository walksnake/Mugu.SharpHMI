# 触屏、图表与多语言

[SharpHMI Wiki](README.md)　/　06

本页从 [TankDemo](../../examples/SharpHMI/TankDemo/) 的“控制与输入”“图形与仪表”和“趋势曲线”三页抽出常用写法。示例里的 `h` 前缀都映射到 `urn:mugu:sharphmi`。

## 让普通 WPF 输入框支持触摸

在应用级 `HmiResources` 内设置一次。下面的配置启用内置键盘，并让普通输入框默认采用数字布局。

~~~xml
<h:HmiResources.TouchInput>
    <h:TouchInput AutoAttach="True" DefaultLayout="Decimal" Provider="BuiltIn"/>
</h:HmiResources.TouchInput>
~~~

按字段语义选择布局。批号可能含字母和中文，液位需要小数，密码使用原生密码控件。

~~~xml
<StackPanel>
    <TextBox Name="BatchDraft" h:Keyboard.Layout="Text"/>
    <TextBox Name="LevelDraft" h:Keyboard.Layout="Decimal" MaxLength="6"/>
    <PasswordBox Name="LoginPassword"/>
</StackPanel>
~~~

![双罐上限输入框下方的触屏数字键盘](../ui/sharphmi/keyboard.png)

点“完成”先回填普通编辑框，是否发命令取决于页面绑定。取消编辑时草稿应丢弃。明确指定数字布局的字段只提供数字键。输入框下方空间不足时会[向上展开](../ui/sharphmi/keyboard-above.png)。两侧都不足时会缩小，建议在目标 DPI、分辨率和实际触控区域复验。

需要按 Enter 校验并提交、移动整个画布避让键盘时，使用下一页的 `InlineNumberPad` 和 `Point.Action="Edit"`。两种编辑方式的提交时机不同。

## 让仪表随质量变化

[Gallery.xaml](../../examples/SharpHMI/TankDemo/Gallery.xaml) 使用同一个点同时驱动指针和质量。下面片段可放在双罐应用的页面内。

~~~xml
<h:DialGauge Mode="Pointer" Height="155" Unit="%"
    Value="{h:Read Calc.BPercent, Field=Value}"
    IsGood="{h:Read Calc.BPercent, Field=IsGood}"
    Warning="{h:Read Calc.BHighPercent, Field=Value}"/>
~~~

| 控件 | 输入或反馈 | 容易忽略的行为 |
| --- | --- | --- |
| `DialGauge` | `Ring`、`Arc`、`Pointer` | 阈值着色仅作显示。质量无效时指针隐藏 |
| `Knob` | `Minimum`、`Maximum`、`Step`、`Value` | 旋转修改本地值，松手不会自动写 PLC |
| `GroupButton` | 子项的 `GroupButton.Value` | 模式选中态应跟随采样反馈 |
| `Chart` | `ItemsSource`、`SelectedSample` | 缺样时标出断点，避免连接两段不连续的记录 |
| `PieChart3D` | `PieSlice`、`SelectedIndex` | 份额需要非负有限值，检查总和为零的显示 |
| `AnimatedImage`、`CodeImage` | 运行状态、图像或业务文本 | 动画播放状态与设备反馈分开核对，码图内容先验证长度和字符集 |

## 组织趋势与 XY 数据

页面中使用以下控件时，`History`、`Pairs` 和 `Slices` 由宿主视图模型提供。双罐示例则在[趋势页后台](../../examples/SharpHMI/TankDemo/Trends.xaml.cs)直接给控件赋值。

~~~xml
<StackPanel>
    <h:Chart Mode="Time" Height="220" Minimum="0" Maximum="100" Unit="%" ItemsSource="{Binding History}"/>
    <h:Chart Mode="XY" Height="220" ItemsSource="{Binding Pairs}"/>
    <h:PieChart3D Height="220" ItemsSource="{Binding Slices}"/>
</StackPanel>
~~~

1. 时间曲线按采样顺序提供 `ChartSample(X, Y, IsGood)`，X 为 Unix 毫秒时间戳。取值为空时把 `IsGood` 设为 `false`，曲线在这里断开。
2. XY 曲线用相同记录时间匹配 A、B 样本。任一侧缺样就把该对标为无效。按数组下标硬配对会把不同时间的读数连在一起。
3. 双罐示例每秒刷新，查询最多 300 条记录。页面卸载后计时器停止，后台采集和生产存储继续运行。
4. 打开“自动循环”，点选实测点查看 `SelectedSample`，再缩放和复位。断开 B 站后检查图上缺口，恢复连接后检查新段。

## 主题和语言切换

[Theme.xaml](../../examples/SharpHMI/TankDemo/Theme.xaml) 管理颜色和样式，[Words.xaml](../../examples/SharpHMI/TankDemo/Words.xaml) 定义资源键 `Words`。在 `App.xaml` 合并这两个资源文件后，页面可以这样使用。

~~~xml
<TextBlock Text="{h:Tr Overview}" Style="{StaticResource Title}"/>
~~~

新增词条时，在两种语言中为同一个 `Key` 写入不同的 `Text`。设置 `HmiResources.Current.Language` 切换翻译，按当前文化、父文化、默认语言和键名回退。若还要替换语言相关的资源字典，使用 `SwitchLanguage`。测试时保留当前页面和草稿，观察切换后单位、长文本换行和按钮宽度。

更多布局、自定义输入适配器和图形参数见[控件参考](../SharpHMI/reference/sharphmi-elements.md)。

---

[上一页 · 写入回执与丢应答处理](writes.md)　｜　[下一页 · 输送线的权限、联锁与点动](operations.md)
