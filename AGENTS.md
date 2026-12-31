# Repository Guidelines

## 项目结构

SharpHMI 是 .NET 10 WPF 触屏类库。源代码在 `src/SharpHMI/`。

- `Abstractions/` 定义驱动契约，`Core/` 协调点位读写。新协议放入 `Plugins/`，通过 `*.hmi.json` 清单和依赖注入加载，保持核心层独立。
- `Wpf/` 提供绑定，`Elements/` 提供图形控件，`Input/` 处理触屏输入。
- 从 `examples/SharpHMI/QuickStart/` 了解最小应用。双罐示例的主题和多语言资源在同级 `TankDemo/` 的 `Theme.xaml` 和 `Words.xaml`。

## 离线构建与运行

在 Windows 上使用 PowerShell 7 和符合 [global.json](global.json) 的 .NET SDK 10.0.301 或兼容版本。先按[开发手册](docs/SharpHMI/reference/sharphmi.md)准备离线包，再从仓库根目录执行。

```powershell
# 编译解决方案
dotnet build src/SharpHMI/SharpHMI.slnx -c Release
# 离线发布双罐和七站示例
pwsh -NoProfile -File scripts/build.ps1
# 启动双罐示例，使用两个本机 Modbus TCP 模拟从站
./tests/.build/sharphmi/demo/Mugu.SharpHMI.TankDemo.exe
```

不要提交 `tests/.build/` 下的包、数据库或日志。未经明确授权，禁止联网或连接现场 PLC。

## 编码约定

遵循 [.editorconfig](.editorconfig)。使用 UTF-8、LF 和 4 个空格缩进，JSON、XML、csproj、props 用 2 个空格。类型用 `PascalCase`，接口以 `I` 开头，变量和参数用 `camelCase`。用简体中文注释说明设计原因。构建将警告视为错误。

## 定向测试

`tests/SharpHMI/` 下的 C# 测试以可执行项目运行。除纯数据模型外，修改逻辑时同步补充单元测试，按 `MethodName_Scenario_ExpectedResult` 命名。

- 在 `UnitTests/Core/` 和 `UnitTests/Protocols/` 中，从对应的 `Program.Main()` 调用新增用例。
- `IntegrationTests/Elements/` 通过 `[Case]` 发现用例。插件变更需同时覆盖接口模拟和独立插件集成测试。

```powershell
pwsh -NoProfile -File scripts/SharpHMI/test-sharphmi.ps1 -Area Core -Offline
```

`Core` 运行核心单元测试。修改 S7 驱动时将区域换为 `S7`。仅验证受影响区域，未经明确要求不跑全量测试。

## 提交与评审

开发前阅读[设计索引](docs/SharpHMI/design/index.md)，在 `docs/development/` 记录方案和验收步骤，确认后实施。完成后更新 `docs/HANDOVER.md`。计划和交接仅在本地维护，公开变更请在 PR 中说明设计与验证结果。

沿用迁入提交的简体中文摘要，写明动作和范围，例如“修复 S7 单点读取失败影响整站的问题”。建议 PR 说明变更原因、影响模块、验证命令和结果。有相关议题时附链接，界面变更附前后截图。
