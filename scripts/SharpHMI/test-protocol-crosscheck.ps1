# 默认只复用本地缓存，首次准备需显式指定 -Prepare。
param([switch]$Prepare)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/sharphmi-env.ps1"
$work = Join-Path $HmiOut 'crosscheck'
$project = Join-Path $HmiRoot 'tests/SharpHMI/IntegrationTests/CrossCheck'
$revision = '3092e71fd31344cbd48241309422e76f87ef6af7'
$archive = Join-Path $work 'moz.zip'
$source = Join-Path $work "source/moz-$revision"
$lock = Join-Path $project 'requirements.txt'
$hash = (Get-FileHash -LiteralPath $lock).Hash
New-Item $work -ItemType Directory -Force | Out-Null
$env:PYTHONPATH = Join-Path $work "py-$($hash.Substring(0,12))"
$env:PYTHONNOUSERSITE = '1'
$env:PYTHONDONTWRITEBYTECODE = '1'
$env:PYTHONUTF8 = '1'
$env:APPDATA = $env:LOCALAPPDATA = $env:USERPROFILE = $env:HOME = $work
$env:NUGET_PACKAGES = Join-Path $work 'packages'
$env:RestoreSources = Join-Path $HmiOut 'feed'
if ($Prepare) { $env:RestoreSources = "https://api.nuget.org/v3/index.json;$env:RestoreSources" }

# 仅允许使用锁定的 Windows x64 轮子，避免触发源码构建及外部工具安装。
function Initialize-CrossCheckPython {
    python -B -S -c "import sys; sys.exit(0 if sys.version_info[:2]==(3,14) and sys.platform=='win32' and sys.maxsize>2**32 else 1)"
    if ($LASTEXITCODE) { throw '需要 Windows 64 位 Python 3.14' }
    $marker = Join-Path $env:PYTHONPATH 'installed.sha256'
    if ((Test-Path $marker) -and (Get-Content $marker -Raw).Trim() -eq $hash) { return }
    if (!$Prepare) { throw '请先使用 -Prepare 准备独立的 Python 依赖' }
    $env:PIP_CONFIG_FILE = 'nul'
    python -B -m pip --isolated --disable-pip-version-check install --index-url https://pypi.org/simple --no-compile `
        --cache-dir "$work/cache" --only-binary=:all: --require-hashes --target $env:PYTHONPATH -r $lock
    if ($LASTEXITCODE) { throw '第三方模拟器依赖校验或安装失败' }
    [IO.File]::WriteAllText($marker, $hash)
}

# 锁定原版 moz 提交和下载摘要，保持第三方源码与生产工程隔离。
function Initialize-CrossCheckMoz {
    if (!(Test-Path $archive)) {
        if (!$Prepare) { throw '请先使用 -Prepare 下载 moz' }
        Invoke-WebRequest "https://codeload.github.com/bamchoh/moz/zip/$revision" -OutFile $archive
    }
    if ((Get-FileHash $archive).Hash -ne '399EC9069BF34704791A286F3749D8F6B34B01E26D1B99F6352EB70E228ABD78') {
        throw 'moz 压缩包摘要不符'
    }
    if (!(Test-Path "$source/src/Moz.Cli/Moz.Cli.csproj")) {
        Expand-Archive -LiteralPath $archive -DestinationPath "$work/source"
    }
    dotnet build "$source/src/Moz.Cli" -c Release -o "$work/moz" -v:q -p:NuGetAudit=false -m:2 /nr:false
    if ($LASTEXITCODE) { throw 'moz 编译失败，请核对本地缓存' }
}

Push-Location $HmiRoot
try {
    Initialize-CrossCheckPython
    Initialize-CrossCheckMoz
    dotnet build $project -c Release --artifacts-path "$work/build" -v:q -p:NuGetAudit=false -m:3 /nr:false
    if ($LASTEXITCODE) { throw '互操作入口编译失败' }
    python -B -S "$project/run.py" $work
    if ($LASTEXITCODE) { throw "互操作复核失败，详见 $work/evidence.json 及本次进程输出" }
    Write-Output "互操作复核通过 $work/evidence.json"
}
finally { Pop-Location }
