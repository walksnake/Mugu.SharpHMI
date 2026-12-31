#Requires -Version 7.0
# 日常构建默认离线，验收选择两个独立的示例数据库。
param([ValidateSet('Hmi')][string]$Target = 'Hmi', [switch]$WithTests, [switch]$Pack, [switch]$Consumer)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/SharpHMI/build-sharphmi.ps1" -Offline -Pack:$Pack -Consumer:$Consumer
if ($WithTests) {
    & "$PSScriptRoot/SharpHMI/test-sharphmi.ps1" -Area Demo -Offline
    & "$PSScriptRoot/SharpHMI/test-sharphmi.ps1" -Area ProtocolDemo -Offline
}
