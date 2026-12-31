# SharpHMI 触屏输入和专用控件

使用 `net10.0-windows` 和 WPF。主包会引入 `Mugu.SharpHMI.Input` 与 `Mugu.SharpHMI.Elements`。下方片段中的 `h` 统一映射到 `urn:mugu:sharphmi`。可直接查看[双罐配置](../../../examples/SharpHMI/TankDemo/App.xaml)、[图形与仪表](../../../examples/SharpHMI/TankDemo/Gallery.xaml)、[控制输入](../../../examples/SharpHMI/TankDemo/ControlsPage.xaml)及[趋势曲线](../../../examples/SharpHMI/TankDemo/Trends.xaml)。

## 1. 触屏输入

在应用资源的 `h:HmiResources` 中配置一次。每个 WPF UI 线程只应注册一份。启动后创建的普通窗口和对话框也能接入。点击真实编辑框才打开键盘，切页、字段被回收、关闭窗口和取消将丢弃键盘中的草稿。

~~~xml
<h:HmiResources.TouchInput>
    <h:TouchInput AutoAttach="True" DefaultLayout="Decimal" Provider="BuiltIn"/>
</h:HmiResources.TouchInput>
~~~

~~~xml
<StackPanel>
    <TextBox h:Keyboard.Layout="Text" Text="{Binding Name, Mode=TwoWay, UpdateSourceTrigger=Explicit}"/>
    <TextBox h:Keyboard.Layout="Decimal" MaxLength="6" Text="85.5"/>
    <PasswordBox MaxLength="32"/>
    <ComboBox IsEditable="True" h:Keyboard.Layout="Text"/>
    <DatePicker h:Keyboard.Layout="Text"/>
    <RichTextBox h:Keyboard.Layout="Text"/>
    <TextBox IsReadOnly="True" Text="只读字段"/>
</StackPanel>
~~~

| 设置或控件 | 用法和边界 |
|---|---|
| `AutoAttach="False"` | 禁止自动显示，宿主仍可在 UI 线程调用 `Mugu.SharpHMI.Wpf.Keyboard.Show(editor)` 和 `Keyboard.Cancel()` |
| `Keyboard.Layout` | `Text`、`Integer`、`Decimal`、`Password`、`None` 和 `Default`。属性可从父级继承，`None` 排除自动与手动输入 |
| `Provider` | `BuiltIn` 直接使用内置面板。`Auto` 和 `System` 优先询问 `IKeyboardProvider`，接管失败则回退内置面板。默认实现检查已可见的 Windows 屏幕键盘和输入面板窗口，不启动外部进程。各系统镜像的键盘窗口识别需实测 |
| `TextBox` | 支持选区替换、全选、删除、光标、大小写、数字与符号。多行框提供换行。完成时保留原绑定并更新可写源。只允许绑定本地草稿，设备写入需另行确认 |
| 数字输入 | 支持正负值，十进制使用打开时的输入文化。非法数字保留编辑面板。项目精度、范围和工程量转换仍由业务命令验证 |
| `PasswordBox` | 使用独立安全缓冲，显示掩码，关闭中文候选。密码完成时才交给密码框。普通文本框设置密码布局只能遮盖键盘预览，敏感值应使用 `PasswordBox` |
| `RichTextBox` | 仅修改选区或当前插入点。保留其他段落以及原选区内共有的字符样式，不能用来编辑整篇文档的排版 |
| `ComboBox`、`DatePicker`、`DataGrid` | 接入可编辑组合框、日期模板的实际文本框和编辑中的表格单元格。原生下拉、日历、日期解析及表格行提交仍由原控件负责 |

未指定用途的输入框默认显示带小数点的数字键盘，可点 ABC 输入文字，再点 123 返回。显式 Decimal、Integer 字段仅显示对应的数字键盘。批号、用户名、配方名和可编辑下拉框可显式设为 Text。PasswordBox 保持独立的掩码键盘。

键盘优先在输入框[正下方](../../ui/sharphmi/keyboard.png)显示，间隔 6 DIP。下方空间不足时放到[正上方](../../ui/sharphmi/keyboard-above.png)。靠近左右边缘时水平内移。上下都不足时选择可用高度较大的一侧等比缩小，原页面不会自动滚动。按键基准高度 48 DIP，缩放后的实际尺寸需在目标屏检查。自定义模板缺少装饰层时尝试使用局部弹窗。自定义控件可将 `ITextEditorAdapter` 注册到 `TouchInput.Adapters`。

点击“中文”，输入单字拼音或工控常用词的完整拼音，例如 `peifang` 后点“配方”，再点“完成”。已输入拼音但尚未选字时，完成会提示先选字。内置字库支持单字、多音字和一组工控词，不做自动分词或云端预测。可通过 `TouchInput.Candidates` 注入 `ICandidateProvider` 替换候选服务。

## 2. 仪表与旋钮

~~~xml
<UniformGrid Columns="3">
    <h:DialGauge Mode="Pointer" Height="155" Unit="%" Minimum="0" Maximum="100" Warning="85"
                 Value="{h:Read Calc.BPercent, Field=Value}" IsGood="{h:Read Calc.BPercent, Field=IsGood}"/>
    <h:DialGauge Mode="Arc" Height="155" Unit="%" Value="71.5" Warning="85"/>
    <h:Knob Name="DraftKnob" Height="155" Minimum="0" Maximum="100"
            Step="0.5" Value="{Binding DraftValue, Mode=TwoWay}" Unit="%"/>
</UniformGrid>
~~~

- `DialGauge.Mode` 可选 `Ring`、`Arc` 和 `Pointer`。原始值越界时仅限制弧长与指针角度，读数仍显示实际值。质量无效时显示“无效”并隐藏指针。阈值着色只用于画面提示。
- `Knob` 从按下位置记录角度差，跨越正负 180 度使用短路径，按 `Step` 取最近的本地步长。松手不自动提交设备。需要独立的预览与确认命令。

## 3. 趋势、XY 和三维饼图

~~~xml
<StackPanel>
    <h:Chart Mode="Time" Height="240" Minimum="0" Maximum="100" Unit="%" ItemsSource="{Binding History}"/>
    <h:Chart Mode="XY" Height="240" ItemsSource="{Binding Pairs}"/>
    <h:PieChart3D Height="240" ItemsSource="{Binding Slices}" SelectedIndex="{Binding Index, Mode=TwoWay}"/>
</StackPanel>
~~~

| 数据 | 说明 |
|---|---|
| `ChartSample(double X, double Y, bool IsGood = true)` | 时间趋势传入按采样先后排列的 Unix 毫秒时间戳，显示为本地时间。XY 传入同次关联的 X、Y。两个模式都保留输入顺序，缺样用 `IsGood=false` 断开线段 |
| `Chart` | 触摸曲线附近选择实测点，读取 `SelectedSample`。使用减号、加号和 `1×` 缩放与复位。时间轴按横向显示像素聚合并保留首尾和极值，XY 不拆分或重排样本 |
| `PieSlice(string Label, double Value)` | 非负有限份额。扇区和图例共享原索引，点选任意一处改变 `SelectedIndex`。合计为零时给出提示。长标签可换行，图例可滚动 |

控件接受普通快照或 `ObservableCollection<T>`。在 UI 线程交付数据，后端采集、配对、分页和保留期限由数据服务负责。历史库过大时按窗口查询，避免把整库一次加载到视图。

## 4. 码图和多帧图像

~~~xml
<StackPanel>
    <h:CodeImage Format="Qr" Text="配方 A-1024" Height="160"/>
    <h:CodeImage Format="Code128" Text="SHMI-1024" ShowText="True" Width="290" Height="120"/>
    <h:CodeImage Format="Ean13" Text="4006381333931" Width="296" Height="120"/>
    <h:AnimatedImage Width="128" Height="128" IsPlaying="True"
                     Source="pack://application:,,,/Mugu.SharpHMI.Elements;component/Assets/Fan.gif"/>
</StackPanel>
~~~

- `CodeImage` 按显示器 DPI 使用整数像素单元并保留静区。QR 使用 UTF-8，实际容量受编码字节数限制。Code 128 接受至多 80 个可打印 ASCII 字符。EAN-13 需要包括校验位的 13 位数字。空间不足、内容非法或编码器不可用时报告 `Error`，不会显示旧码。可通过 `Encoder` 属性替换 `ICodeEncoder`。
- `AnimatedImage` 读取本机文件或应用资源的 GIF。按帧延时和循环信息播放，支持透明叠加、局部帧、还原背景和还原前一帧。隐藏或暂停时停止调度，卸载释放帧。仅使用可信本地资源，合成帧总像素上限为 3200 万。

## 5. 依赖与再分发

| 工程 | NuGet 包 | 随包提供的许可文本 |
|---|---|---|
| `Mugu.SharpHMI.Input` | `ToolGood.Words.Pinyin` 3.1.0.4 | [MIT，Copyright (c) 2020 ToolGood](../../../src/SharpHMI/Input/ToolGood.Words.Pinyin.LICENSE) |
| `Mugu.SharpHMI.Elements` | `ZXing.Net` 0.16.11，作者 Michael Jahn | [Apache License 2.0](../../../src/SharpHMI/Elements/ZXing.Net.LICENSE) |

两个类库的 nupkg 各自包含 `ThirdParty/` 下的许可文本。宿主分发依赖组件时应保留相应文本和署名。示例风扇 GIF 为本项目生成的动画资源。

## 6. 按钮、反馈与输入

单色图标可设置 `TintIcon=True` 随按钮前景变色，彩色图标默认保留原色。按压中的视觉反馈可使用只读附加属性 `Press.Holding`，它表示当前输入状态，不能用作设备动作反馈。

- `SelectableButton` 继承 Button。Text、Icon、Orientation 和 SelectedBackground 控制外观，Selected 只跟随绑定源。可将其作为 `GroupButton` 的直接子项，分别设置唯一的 `GroupButton.Value`。父级 SelectedValue 接收实际路由或反馈，Command 得到候选值，IsPending 阻止重复请求。
- 普通 Button 和 SelectableButton 均支持 `Press.Command`、`Press.ReleaseCommand` 及毫秒级 `Press.Delay`。默认立即触发，提前松开或失焦取消。按住写操作不要再注册普通 Click 或 Command。实际释放由宿主调用 `JogCoordinator.End`，使用与 BeginAsync 相同的完整点键及按压号，检查返回回执。
- `StatusIndicator.State` 接收可空布尔值。无效、过期、缺口或缺失时传 null，显示问号。使用 OnColor、OffColor、UnknownColor 区分状态。
- `NumericEditor.Begin` 冻结反馈、版本及显示文本。编辑期间保留草稿，确认时调用 Candidate 检查最新版本、范围、WriteFactor 及 RawType，再由应用预览和提交。
- AlarmPanel 与 AlarmBanner 可使用同一 ResolveMessage 委托，返回 null 时回退到原有词库。

## 7. 定向检查

在仓库根目录执行触屏和图形测试。还原使用项目脚本指定的源，已还原后可以 `--no-restore` 构建。

~~~powershell
. ./scripts/SharpHMI/sharphmi-env.ps1
$env:HMI_ELEMENTS_EVIDENCE = Join-Path $HmiOut 'evidence/elements'
dotnet run --project tests/SharpHMI/IntegrationTests/Elements/ElementsTests.csproj -c Release
~~~

这些 Windows WPF 用例通过 STA 窗口检查默认键帽、上下翻转和边缘定位、草稿、选区、密码、中文候选、富文本格式、显式绑定、只读、组合框、日期、行回收、独立弹窗、系统提供者替身、曲线极值和缺口、XY 配对、旋钮角度、饼图网格与选择、GIF 局部合成与停播、码图像素解码。码图验证使用 ZXing.Net 解码器读取最终渲染的像素。

尚待目标硬件确认的内容包括实体触摸及手套操作、系统输入面板接管、多屏 DPI 与旋转、扫码枪读取、图形加速差异及项目最大数据规模。离屏渲染与合成输入不能替代这些现场结果。
