# 从空目录创建 WPF 工程

[SharpHMI Wiki](README.md)　/　02

下面创建一个独立的 `LevelPanel` 工程，只含一个项目文件和两个 XAML 文件。它与 QuickStart 共用同一套读写规则，还会在数值失效时禁用进度条。工程通过 NuGet 获取依赖，无需克隆 SharpHMI 仓库。

## 1. 准备空目录

在 Windows 开发机上安装 .NET 10 SDK，打开 PowerShell 7，进入准备存放工程的目录。使用以下命令新建练习目录。

~~~powershell
$panel = "./LevelPanel"
New-Item -ItemType Directory -Path $panel
~~~

若该目录已经有项目，请另选空目录。已有 WPF 应用可直接看第 6 步。

## 2. 创建 LevelPanel.csproj

将下面三个完整文件放在 `LevelPanel` 目录。只需引用 [Mugu.SharpHMI.Wpf](https://www.nuget.org/packages/Mugu.SharpHMI.Wpf/1.0.0-preview.3)，NuGet 会一同还原内存模拟、Modbus、输入与控件依赖。

~~~xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Mugu.SharpHMI.Wpf" Version="1.0.0-preview.3" />
  </ItemGroup>
</Project>
~~~

## 3. 创建 App.xaml

`StartupUri` 指向窗口。`DefaultDevice` 让单站应用能使用 `Level` 短名。`AllowWrites` 与 `Access` 共同声明写入权限。所有动作都写原始点，计算点只供显示。

~~~xml
<Application x:Class="LevelPanel.App"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:h="urn:mugu:sharphmi" StartupUri="MainWindow.xaml">
    <Application.Resources>
        <ResourceDictionary>
            <ResourceDictionary.MergedDictionaries>
                <h:HmiResources DefaultDevice="Tank">
                    <h:HmiResources.Devices>
                        <h:Device Id="Tank" Driver="Memory" AllowWrites="True">
                            <h:Device.Tags>
                                <h:Tag Id="Level" Type="UInt16" Initial="485"
                                    Access="ReadWrite" Minimum="0" Maximum="1000"/>
                            </h:Device.Tags>
                        </h:Device>
                    </h:HmiResources.Devices>
                    <h:HmiResources.Calculations>
                        <h:ComputedTag Id="Percent" Function="Divide" Args="Level,10"/>
                    </h:HmiResources.Calculations>
                    <h:HmiResources.Actions>
                        <h:PointAction Id="SetLevel" Target="Level"
                            Function="Multiply" Args="$input,10"/>
                    </h:HmiResources.Actions>
                </h:HmiResources>
            </ResourceDictionary.MergedDictionaries>
        </ResourceDictionary>
    </Application.Resources>
</Application>
~~~

## 4. 创建 MainWindow.xaml

文本框的值通过 `CommandParameter` 传给 `SetLevel`。回执绑定原始点 `Level`。窗口不需要手动创建引擎，也无需编写后台文件。

~~~xml
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:h="urn:mugu:sharphmi" Title="液位练习" Width="520" Height="500"
    WindowStartupLocation="CenterScreen" FontSize="20">
    <StackPanel Margin="28">
        <TextBlock Text="模拟罐液位 (%)"/>
        <TextBlock Text="{h:Connection Tank}"/>
        <TextBlock Text="{h:Read Calc.Percent}" FontSize="40"/>
        <ProgressBar Maximum="100" Height="24" Margin="0,12"
            IsEnabled="{h:Read Calc.Percent, Field=IsGood}"
            Value="{h:Read Calc.Percent, Field=Value}"/>
        <TextBox Name="Draft" Height="48" h:Keyboard.Layout="Decimal"/>
        <Button Content="预览并写入" Height="54" Margin="0,12"
            Command="{h:Invoke SetLevel}"
            CommandParameter="{Binding ElementName=Draft, Path=Text}"/>
        <TextBlock Text="{h:WriteResult Level}" TextWrapping="Wrap"/>
        <TextBlock Text="{h:Read Calc.Percent, Field=Error}" TextWrapping="Wrap"/>
    </StackPanel>
</Window>
~~~

## 5. 从 NuGet.org 还原并启动

继续使用第 1 步的 PowerShell 会话，保持当前目录是 `LevelPanel` 的上一级。使用[完整离线源](deployment.md#离线还原)时，将下面的源地址换成与 `LevelPanel` 同级的 `./feed`。

~~~powershell
dotnet restore $panel --source https://api.nuget.org/v3/index.json
dotnet build $panel -c Release --no-restore
dotnet run --project $panel -c Release --no-build
~~~

看到“液位练习”后输入 `60`，确认 `485 → 600`，检查读数为 60。想验证只读模式，可以只把设备的 `AllowWrites` 改为 `False` 并重新构建。此时读数正常，写按钮不可用。

## 6. 迁入已有 WPF 应用

在已有应用的 `.csproj` 所在目录执行以下命令。如果已经按第 2 步添加包引用，无需再次安装。

~~~powershell
dotnet add package Mugu.SharpHMI.Wpf --version 1.0.0-preview.3 --source https://api.nuget.org/v3/index.json
~~~

| 已有内容 | 如何合并 |
| --- | --- |
| 已有 `Application` 和窗口 | 保留自己的 `x:Class` 和启动逻辑，仅合并 `HmiResources` 及需要的控件 |
| 已有资源字典 | 在现有 `MergedDictionaries` 中添加资源，整个应用只注册一份 `HmiResources` |
| 使用后台初始化设备 | 在 `base.OnStartup(e)` 之前完成配置，参考[输送线宿主](../../examples/SharpHMI/PointDemo/App.xaml.cs) |
| 即将接入第二台设备 | 移除 `DefaultDevice`，把 `Level` 等短名改为 `Tank.Level`，保留 `Calc.Percent` |
| 需要账户、配方或审计 | 加入生产模块和存储，按[生产管理](production.md)的顺序合并资源 |

确认新窗口可用后再更换驱动。用逻辑键隔离地址差异，先检查只读样本的单位与质量，再设计需要授权的动作。

---

[上一页 · 第一次运行与写入确认](quickstart.md)　｜　[下一页 · 应用启动、采集与关闭](architecture.md)
