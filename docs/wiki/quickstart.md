# 第一次运行与写入确认

[SharpHMI Wiki](README.md)　/　01

用 [QuickStart](../../examples/SharpHMI/QuickStart/) 跑通一条完整路径。程序显示模拟罐液位，接受一个百分数，预览换算后的整数，确认后把值写回内存。这个示例没有外部连接，也不需要创建账户。

## 1. 先确认环境

使用 Windows、PowerShell 7 和 .NET 10 SDK。在有 [global.json](../../global.json) 的仓库根目录执行以下命令。

~~~powershell
$PSVersionTable.PSVersion
dotnet --version
dotnet --list-runtimes
~~~

SDK 基准版本为 `10.0.301`，采用 `latestFeature` 策略且不使用预览版。运行 WPF 需要 `Microsoft.WindowsDesktop.App 10.x`。只有运行时的电脑可以运行匹配的已发布示例，编译需要 SDK。

## 2. 用 NuGet 包运行示例

[QuickStart.csproj](../../examples/SharpHMI/QuickStart/QuickStart.csproj) 通过 `UseHmiPackage=true` 启用 NuGet 包模式。仓库的 [NuGet.Config](../../NuGet.Config) 清空了继承的包源。以下命令显式指定 NuGet.org 和包缓存，只影响本次还原。

~~~powershell
dotnet restore examples/SharpHMI/QuickStart -p:UseHmiPackage=true --source https://api.nuget.org/v3/index.json --packages ./tests/.build/sharphmi/packages
~~~

检查项目声明的 `Mugu.SharpHMI.Wpf` 版本为 `1.0.0-preview.3`。使用[离线包源](deployment.md#离线还原)时，只需将上面的地址换成 `./tests/.build/sharphmi/feed`。没有克隆仓库也可以按[三个完整文件](project.md)创建独立应用。

## 3. 启动并观察

~~~powershell
dotnet run --project examples/SharpHMI/QuickStart -c Release --no-restore -p:UseHmiPackage=true
~~~

窗口标题为“SharpHMI · 离线入门”。等第一批样本到达，再按顺序做以下练习。

| 操作 | 预期现象 | 验证的行为 |
| --- | --- | --- |
| 观察首屏 | 数字为 48.5，进度条接近一半 | 内存点初值 `485`，除以 10 后显示 |
| 在输入框填写 `60`，完成输入 | 读数仍为 48.5 | 编辑框保存草稿 |
| 点“预览并写入”，选择取消 | 确认框给出 `485 → 600`，取消后原值不变 | 预览和发送分离 |
| 再点一次，选择确认 | 读数变为 60，进度条同步更新 | 写入后按采样值显示 |
| 输入 `60.05`，尝试预览 | 提示精度超限，仍为 60 | `600.5` 无法作为整数点的值 |
| 输入 `101`，尝试预览 | 提示越界，仍为 60 | `1010` 超过原始上限 `1000` |
| 关闭后重新运行 | 恢复为 48.5 | 内存站按配置重建，未做数据持久化 |

小数分隔符按当前输入文化处理。若软键盘限制了精度，可用实体键盘在草稿框输入再提交。

## 4. 改一个值验证绑定

打开 [App.xaml](../../examples/SharpHMI/QuickStart/App.xaml)，在 `Level` 声明中临时将 `Initial="485"` 改为 `Initial="720"`，重新运行。这次应显示 72。注意保留 `Function="Divide" Args="Level,10"` 和写动作里的 `Multiply`，否则读写单位会不一致。练习后改回原值。

[MainWindow.xaml](../../examples/SharpHMI/QuickStart/MainWindow.xaml) 中的两个绑定来自同一个计算点。文本显示格式化值，进度条需要数值属性。

~~~xml
<TextBlock Text="{h:Read Calc.Percent}" FontSize="40"/>
<ProgressBar Height="24" Maximum="100" Value="{h:Read Calc.Percent, Field=Value}" Margin="0,12"/>
~~~

## 接下来运行哪个示例

- 想从头创建自己的工程，继续下一页。
- 想看实际协议收发，先[发布双罐示例](deployment.md)，再按[双罐步骤](../../examples/SharpHMI/README.md)试一次写入。
- 打不开窗口或按钮一直不可用，先查[还原、启动与写入问题](troubleshooting.md)。

---

[回到目录](README.md)　｜　[下一页 · 从空目录创建 WPF 工程](project.md)
