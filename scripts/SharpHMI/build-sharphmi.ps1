# 仅构建 SharpHMI。还原源与缓存都局限于进程，日常复验可用 -Offline。
param([switch]$Offline, [switch]$Pack, [switch]$Consumer)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/sharphmi-env.ps1"
$feed = Join-Path $HmiOut 'feed'
$release = Join-Path $HmiOut 'demo'
$version = '1.0.0-preview.3'
$protocol = Join-Path $HmiOut 'protocol-demo'
if ($Offline) { $env:RestoreSources = $feed }

# 每一步检查退出码，防止向用户交付旧包。
function Invoke-HmiSdk {
    & dotnet @args -m:2 /nr:false -v:q
    if ($LASTEXITCODE -ne 0) { throw "SharpHMI 构建步骤失败 $args" }
}

# 在本机缓存与新消费工程之间建立独立、可重复使用的离线源。
function Copy-HmiDependencies {
    Get-ChildItem -LiteralPath $env:NUGET_PACKAGES -Recurse -File -Filter '*.nupkg' |
        Where-Object { $_.Name -notlike 'Mugu.SharpHMI.*' } |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $feed -Force }
}

# 打包不包含双罐模拟器和验收夹具。各模块版本同步。
function New-HmiPackages {
    $projects = @('Abstractions','Input','Plugins/Modbus','Plugins/Operations','Core',
        'Plugins/Mitsubishi','Plugins/Fins','Plugins/S7','Plugins/TwinCatAds','Plugins/OpcUa',
        'Elements','Wpf','Production.Abstractions','Plugins/Storage.Sqlite','Production','Production.Wpf')
    foreach ($project in $projects) {
        Invoke-HmiSdk pack "src/SharpHMI/$project" -c Release --no-build -o $feed "-p:Version=$version"
    }
}

# 复制纯 XAML 例子到新的项目目录，确保没有开发工程引用或预热的包缓存。
function Test-HmiConsumer {
    $consumer = Join-Path $HmiOut ('consumer/' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $consumer | Out-Null
    foreach ($name in @('App.xaml','MainWindow.xaml','QuickStart.csproj')) {
        Copy-Item -LiteralPath "examples/SharpHMI/QuickStart/$name" -Destination $consumer
    }
    $env:RestoreSources = $feed
    $env:NUGET_PACKAGES = Join-Path $HmiOut ('cache/' + (Split-Path $consumer -Leaf))
    Invoke-HmiSdk publish $consumer '-p:UseHmiPackage=true' -c Release -o "$HmiOut/quickstart"
    $assets = Get-Content "$consumer/obj/project.assets.json" -Raw | ConvertFrom-Json
    foreach ($entry in $assets.libraries.PSObject.Properties) {
        if ($entry.Value.type -ne 'package') { throw "意外的源码依赖 $($entry.Name)" }
    }
    $exe = Join-Path $HmiOut 'quickstart/QuickStart.exe'
    $process = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden -RedirectStandardError "$HmiOut/evidence/quickstart-errors.log"
    try {
        if (-not $process.WaitForInputIdle(8000)) { throw '入门工程未就绪' }
        Start-Sleep -Milliseconds 1200
        $process.Refresh()
        if (-not $process.Responding -or $process.MainWindowTitle -ne 'SharpHMI · 离线入门') { throw '入门窗口加载失败' }
        if (-not $process.CloseMainWindow() -or -not $process.WaitForExit(5000) -or $process.ExitCode -ne 0) {
            throw '入门工程未正常退出'
        }
    }
    finally {
        if (-not $process.HasExited -and $process.Path -eq $exe) { $process.Kill() }
        $process.Dispose()
    }
    Write-Output "本地消费工程 $consumer"
    if (Test-Path "$HmiOut/quickstart/HmiPlugins/*.hmi.json") { throw '入门应用引入了额外驱动' }
    Test-DriverPackages "$consumer-drivers"
}

# 独立消费者仅从离线包加载驱动及其传递依赖。
function Test-DriverPackages($folder) {
    New-Item -ItemType Directory -Path $folder | Out-Null
    Copy-Item 'tests/SharpHMI/PluginTests/PackageConsumer/*' -Destination $folder -Exclude bin,obj
    Invoke-HmiSdk publish $folder -c Release -o "$folder/out" "-p:HmiVersion=$version"
    & dotnet "$folder/out/PackageConsumer.dll"
    if ($LASTEXITCODE -ne 0) { throw '多协议离线包发现失败' }
    Write-Output "驱动消费工程 $folder"
}

Push-Location $HmiRoot
try {
    Invoke-HmiSdk publish examples/SharpHMI/TankDemo -c Release -o $release "-p:Version=$version"
    Invoke-HmiSdk publish examples/SharpHMI/ProtocolDemo -c Release -o $protocol "-p:Version=$version"
    Copy-HmiDependencies
    foreach ($file in @('src/SharpHMI/Elements/ZXing.Net.LICENSE','src/SharpHMI/Input/ToolGood.Words.Pinyin.LICENSE')) {
        Copy-Item -LiteralPath $file -Destination $release -Force
        Copy-Item -LiteralPath $file -Destination $protocol -Force
    }
    if (Test-Path -LiteralPath 'examples/SharpHMI/README.md') {
        Copy-Item -LiteralPath 'examples/SharpHMI/README.md' -Destination "$release/验收说明.md" -Force
    }
    Copy-Item "$env:NUGET_PACKAGES/microsoft.extensions.logging/10.0.16/THIRD-PARTY-NOTICES.TXT" -Destination $protocol -Force
    Copy-Item 'examples/SharpHMI/ProtocolDemo/README.md' -Destination "$protocol/验收说明.md" -Force
    if ($Pack -or $Consumer) { New-HmiPackages }
    if ($Consumer) { Test-HmiConsumer }
    Write-Output "验收入口 $release/Mugu.SharpHMI.TankDemo.exe"
    Write-Output "多协议入口 $protocol/Mugu.SharpHMI.ProtocolDemo.exe"
}
finally { Pop-Location }
