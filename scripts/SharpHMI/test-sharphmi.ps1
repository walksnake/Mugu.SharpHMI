# 显式选择单个测试范围，只运行 SharpHMI 的定向检查。
param(
    [Parameter(Mandatory)]
    [ValidateSet('Core','Modbus','Elements','Production','Wpf','Demo','Protocols','S7','MelsecFins','TwinCatAds','OpcUa','ProtocolDemo')]
    [string]$Area,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/sharphmi-env.ps1"
if ($Offline) { $env:RestoreSources = Join-Path $HmiOut 'feed' }

# 验收启动与日常启动使用物理隔离的数据库。
function Test-HmiDemo {
    $mixed = $Area -eq 'ProtocolDemo'
    $folder = if ($mixed) { "$HmiOut/protocol-demo" } else { "$HmiOut/demo" }
    $exe = if ($mixed) { "$folder/Mugu.SharpHMI.ProtocolDemo.exe" } else { "$folder/Mugu.SharpHMI.TankDemo.exe" }
    $started = Get-Date
    $process = Start-Process -FilePath $exe -ArgumentList '--verify' -PassThru -WindowStyle Hidden -RedirectStandardError "$HmiOut/evidence/demo-errors.log"
    if (-not $process.WaitForExit(40000)) { throw "示例验收超时，进程 $($process.Id)" }
    $latest = Get-ChildItem -LiteralPath "$folder/checks" -Directory |
        Where-Object { $_.CreationTime -ge $started } | Sort-Object CreationTime -Descending | Select-Object -First 1
    $file = Join-Path $latest.FullName 'acceptance.json'
    if ($process.ExitCode -ne 0) { throw "示例验收失败，请检查 $file 和 $HmiOut/evidence/demo-errors.log" }
    $result = Get-Content $file -Raw | ConvertFrom-Json
    $valid = if ($mixed) { @($result.Stations.PSObject.Properties).Count -eq 7 } else { $result.Pages -eq 9 }
    if (-not $valid -or $result.Result -ne '通过') { throw "验收结果不完整 $file" }
    if ($mixed) {
        $restart = Start-Process -FilePath $exe -ArgumentList @('--verify-restart',$latest.Name) -PassThru -WindowStyle Hidden
        if (-not $restart.WaitForExit(25000) -or $restart.ExitCode -ne 0 -or
            (Get-Content "$($latest.FullName)/restart.json" -Raw | ConvertFrom-Json).Result -ne '通过') {
            throw "重启后核对未决请求失败 $($latest.FullName)"
        }
    }
    Write-Output "示例通过 $file"
}

Push-Location $HmiRoot
try {
    if ($Area -in 'Demo','ProtocolDemo') { Test-HmiDemo }
    else {
        $project = if ($Area -in 'Core','Protocols') { "tests/SharpHMI/UnitTests/$Area" } else { "tests/SharpHMI/IntegrationTests/$Area" }
        dotnet build $project -c Release -m:2 /nr:false -v:q
        if ($LASTEXITCODE -ne 0) { throw "编译失败 $Area" }
        dotnet run --project $project -c Release --no-build
        if ($LASTEXITCODE -ne 0) { throw "验证失败 $Area" }
    }
}
finally { Pop-Location }
