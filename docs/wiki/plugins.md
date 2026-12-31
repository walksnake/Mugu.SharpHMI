# 开发和加载驱动插件

[SharpHMI Wiki](README.md)　/　14

本页沿用仓库中可运行的[独立测试插件](../../tests/SharpHMI/PluginTests/TestPlugin/)，把只读液位 72 交给自定义函数，得到 144。先跑通清单发现和数据路径，再让插件接触实际协议。

## 先选扩展接口

| 需求 | 接口 | 职责边界 |
| --- | --- | --- |
| 新设备协议 | `IDriverProvider`、`IPointDriver` | 按驱动名匹配，每台设备建立独立会话，提供批读和一次写入 |
| 需要原生质量、增量和写入证据 | `IDetailedPointDriver`、`IWriteEvidenceDriver` | 提供会话代次、序号、独立验证读和发送结果 |
| 计算点函数 | `IPointFunction` | 声明 `Id` 和 `Arity`，只对参数求值 |
| 输入变换或操作 | `IPointOperation` | 生成候选值，目标、权限、范围和发送由核心校验 |
| 身份或生产存储 | `IWritePolicy`、`IUserDirectory`、`IStoreFactory` | 使用宿主和生产服务提供的专用入口配置 |

清单扫描自动注册 `IDriverProvider`、`IPointFunction` 和 `IPointOperation`。在独立驱动项目中通过 [NuGet](deployment.md) 引用 `Mugu.SharpHMI.Abstractions`，让设备 SDK 留在插件内。契约见[基本驱动](../../src/SharpHMI/Abstractions/Drivers.cs)、[详细采样](../../src/SharpHMI/Abstractions/DriverSamples.cs)和[点位计算](../../src/SharpHMI/Abstractions/Points.cs)。

## 练习一　加载一个独立插件

1. 打开[插件项目](../../tests/SharpHMI/PluginTests/TestPlugin/Mugu.SharpHMI.TestPlugin.csproj)和 [OtherProvider.cs](../../tests/SharpHMI/PluginTests/TestPlugin/OtherProvider.cs)。公开提供者只匹配 `Other`，每站会话返回键 `Level`、值 72。另一个公开类型 `Twice` 注册函数 `Double`。
2. 已有离线包源时，运行核心分区。测试会创建隔离目录、复制入口 DLL 和生成临时清单，结束后清理。不需要把测试插件装入生产应用。

~~~powershell
pwsh -NoProfile -File scripts/SharpHMI/test-sharphmi.ps1 -Area Core -Offline
~~~

3. 在[用例入口](../../tests/SharpHMI/UnitTests/Core/Program.cs)查找 `Compute_IndependentPlugin_ScalesAndExpires`，沿 `Composition.Discover` 追踪加载。再查 [BoundaryTests](../../tests/SharpHMI/UnitTests/Core/BoundaryTests.cs) 中的无效清单与重复依赖用例。

若要在独立练习宿主手工重现，先把相同的入口程序集放入该宿主输出目录下的 `HmiPlugins/`，同目录创建 `test.hmi.json`。只加载自己构建和确认过的程序集。

~~~json
{
  "Id": "test",
  "Contract": 1,
  "Assembly": "Mugu.SharpHMI.TestPlugin.dll",
  "Requires": []
}
~~~

在空白宿主的应用合并字典内使用下列资源，窗口绑定 `{h:Read Calc.TwiceLevel}`。该替身只返回 `Level`，因此不要给它随意增加其他点名。

~~~xml
<h:HmiResources>
    <h:HmiResources.Devices>
        <h:Device Id="Bench" Driver="Other">
            <h:Device.Tags>
                <h:Tag Id="Level" Type="UInt16"/>
            </h:Device.Tags>
        </h:Device>
    </h:HmiResources.Devices>
    <h:HmiResources.Calculations>
        <h:ComputedTag Id="TwiceLevel" Function="Double" Args="Bench.Level"/>
    </h:HmiResources.Calculations>
</h:HmiResources>
~~~

`test` 是清单 ID，`Other` 是驱动名，`Bench` 是设备名，`Double` 是函数名。这四个名字由不同环节解析。旧式驱动返回短名 `Level`，引擎才会把样本放到 `Bench.Level`。

## 独立文件和 NuGet 包的区别

| 项目 | 手工放置的插件 | 按包引用的插件 |
| --- | --- | --- |
| `Package` | 省略或 `false` | `true` |
| 清单位置 | 输出目录的 `HmiPlugins/` | 同一目录，由构建目标复制 |
| 程序集来源 | 读取清单同目录下的入口文件 | 通过应用依赖图加载，`Assembly` 必须是 `Id + ".dll"` |
| 例子 | 上面的 `test.hmi.json` | [S7 清单](../../src/SharpHMI/Plugins/S7/Mugu.SharpHMI.S7.hmi.json) |

[发现逻辑](../../src/SharpHMI/Core/Composition.cs)只枚举目录顶层的 `*.hmi.json`。`Contract` 必须为 1，`Assembly` 仅填写 DLL 文件名，`Requires` 列出其他清单 ID。重复 ID、依赖缺失或环路会导致启动失败。`Requires` 不负责安装 SDK。插件共享默认加载上下文，不能假设存在独立进程或 SDK 版本隔离。

需要打包时参考[项目构建目标](../../src/SharpHMI/Plugins/Directory.Build.targets)和[传递构建目标](../../src/SharpHMI/Plugins/Driver.targets)。构建和发布后都应检查最终清单与依赖，避免同一提供者被重复注册。

## 练习二　设计真实驱动的采样和写入

- 提供者会作为单例注册。连接、句柄、缓存和取消状态应由各站会话持有。实现 `Create` 时检查地址类型、端点、重叠写区和选项，报告明确的配置错误。
- 基本读取返回短名到有效值的映射。需要逐点报告错误时使用 `DriverSample`，不要用数值零代替失败。详细驱动用 `Epoch` 区分会话，以递增 `Sequence` 区分本会话批次。
- `Full` 提供基线，`Delta` 仅更新涉及的点，`KeepAlive` 不刷新旧值。切换会话后先提供完整基线。`ReadIntent.Verify` 必须发起独立新读。
- `WriteOnceAsync` 接收预期会话和请求号。返回 `NotSent`、`Rejected`、`Unknown` 或 `Acknowledged`，由引擎判定 `Readback`。发送后结果不明时不得在驱动内自动重放。

## 合入前的检查

用替身验证接口和异常隔离，再用独立模拟端验证地址、报文、坏点、超时、重连和应答丢失。让独立消费工程仅从包源引用插件，核对每个驱动名只有一个提供者。参考[包消费测试](../../tests/SharpHMI/PluginTests/PackageConsumer/)与[定向部署验证](deployment.md)。

---

[上一页 · 配方发布、下发与核对](recipes.md)　｜　[下一页 · NuGet 安装与部署检查](deployment.md)
