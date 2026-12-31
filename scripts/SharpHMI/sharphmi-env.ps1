# 仅设置当前进程，将缓存、工具临时文件、包与运行证据保留在仓库内。
$HmiRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$HmiOut = Join-Path $HmiRoot 'tests/.build/sharphmi'
$env:DOTNET_CLI_HOME = $HmiOut
$env:NUGET_PACKAGES = Join-Path $HmiOut 'packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $HmiOut 'http'
$env:NUGET_PLUGINS_CACHE_PATH = Join-Path $HmiOut 'plugins'
$env:TEMP = Join-Path $HmiOut 'temp'
$env:TMP = $env:TEMP
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$env:RestoreSources = "https://api.nuget.org/v3/index.json;$HmiOut/feed"
foreach ($sub in @('packages','temp','feed','evidence')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $HmiOut $sub) | Out-Null
}
