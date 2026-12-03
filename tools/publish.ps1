# 发布 / 部署 AiD，并处理"目标目录带完整性标签"这个坑
#
# 两种模式：
#   -Mode SelfContained   自包含单文件（默认）：目标机不需要装 .NET，产物是一个 exe，适合发给别人。
#   -Mode FrameworkDependent  框架依赖：编译快，适合本机反复迭代（目标机需要 .NET 10 运行时）。
#
# 为什么要有这个脚本：
#   Windows 执行带强制完整性标签的文件时，会把进程完整性压到不高于该文件的标签。
#   如果程序所在目录（或任一上级目录）带 Low 标签，进程就会以 Low 运行，
#   而 Windows 拒绝 Low 完整性进程使用 Windows.Graphics.Capture —— 窗口捕捉只能退回 BitBlt。
#   脚本把产物放到一个干净的目录，并检查/清除完整性标签。
#
# 用法：
#   pwsh -File tools\publish.ps1                                  # 自包含单文件 → %USERPROFILE%\AiD
#   pwsh -File tools\publish.ps1 -Destination D:\Apps\AiD
#   pwsh -File tools\publish.ps1 -Mode FrameworkDependent          # 本机快速迭代
#   pwsh -File tools\publish.ps1 -NoLaunch                         # 只部署不启动

param(
    [ValidateSet('SelfContained', 'FrameworkDependent')]
    [string]$Mode = 'SelfContained',

    [string]$Destination = "$env:USERPROFILE\AiD",

    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $projectRoot 'AiD.csproj'
if (-not (Test-Path $project)) { throw "找不到工程文件：$project" }

# ---------------------------------------------------------------- 找一个带 SDK 的 dotnet
# 注意：C:\Program Files\dotnet 里可能只有运行时，用它会直接失败，所以优先用户目录里的 SDK。
$dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source }
if (-not $dotnet) { throw '找不到 dotnet。请安装 .NET 10 SDK，或把带 SDK 的 dotnet.exe 加入 PATH。' }
$sdks = & $dotnet --list-sdks
if (-not $sdks) { throw "$dotnet 里没有 .NET SDK（只有运行时）。" }

Write-Host "== AiD 发布 ==" -ForegroundColor Cyan
Write-Host "  dotnet      : $dotnet"
Write-Host "  模式        : $Mode"
Write-Host "  目标目录    : $Destination"

# ---------------------------------------------------------------- 发布
# 先发到临时暂存目录（保证不带任何完整性标签），再清点着拷贝到目标目录
$staging = Join-Path $env:TEMP ("AiDPublish-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $staging | Out-Null

try {
    if ($Mode -eq 'SelfContained') {
        Write-Host "`n发布自包含单文件（首次会下载运行时包，稍等）..." -ForegroundColor Cyan
        & $dotnet publish $project -c Release -r win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:DebugType=none `
            -o $staging -v q --nologo
    }
    else {
        Write-Host "`n编译框架依赖版本..." -ForegroundColor Cyan
        & $dotnet build $project -c Release -v q --nologo
        if ($LASTEXITCODE -eq 0) {
            $buildDir = Join-Path $projectRoot 'bin\Release\net10.0-windows10.0.19041.0\win-x64'
            if (-not (Test-Path (Join-Path $buildDir 'AiD.exe'))) { throw "找不到编译产物：$buildDir" }
            Copy-Item (Join-Path $buildDir '*') $staging -Recurse -Force
        }
    }

    if ($LASTEXITCODE -ne 0) { throw "构建失败（exit $LASTEXITCODE）" }

    $stagedExe = Join-Path $staging 'AiD.exe'
    if (-not (Test-Path $stagedExe)) { throw "暂存目录里没有 AiD.exe：$staging" }

    # ---------------------------------------------------------------- 部署
    Write-Host "`n部署到 $Destination ..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null

    # 清掉旧版本文件，但保留 artifacts（里面是自检日志/截图，属于用户数据）
    Get-ChildItem $Destination -Force | Where-Object { $_.Name -ne 'artifacts' } | ForEach-Object {
        Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }

    Copy-Item (Join-Path $staging '*') $Destination -Recurse -Force

    # ---------------------------------------------------------------- 完整性标签
    # 拷贝通常不会带走标签（新文件继承目标目录的标签），但如果目标目录本身带 Low 标签就会出问题，
    # 所以这里显式检查 + 修正。
    Write-Host "`n检查完整性标签 ..." -ForegroundColor Cyan
    $exe = Join-Path $Destination 'AiD.exe'
    $label = (icacls $exe | Select-String -Pattern 'Mandatory Label').Line
    if ($label) {
        Write-Host "  当前标签：$($label.Trim())"
        if ($label -match 'Low') {
            Write-Host "  检测到 Low 标签，正在清除 ..." -ForegroundColor Yellow
            & icacls $Destination /setintegritylevel '(OI)(CI)Medium' /T /C | Out-Null
            $label = (icacls $exe | Select-String -Pattern 'Mandatory Label').Line
            Write-Host "  修正后：$($label.Trim())"
        }
    }
    else {
        Write-Host "  没有完整性标签（正常：进程会以用户自身的完整性运行）" -ForegroundColor Green
    }

    # ---------------------------------------------------------------- 汇总
    $info = Get-Item $exe
    Write-Host "`n完成：" -ForegroundColor Green
    Write-Host "  $($info.FullName)"
    Write-Host "  大小：$([math]::Round($info.Length / 1MB, 1)) MB"
    $version = (Get-Item $exe).VersionInfo.ProductVersion
    if ($version) { Write-Host "  版本：$version" }
    $siblings = (Get-ChildItem $Destination -File | Measure-Object).Count
    Write-Host "  目录内文件数：$siblings$(if ($siblings -le 2) { '（单文件发布）' } else { '（多文件：目标机需要 .NET 10 运行时）' })"
    Write-Host "`n验证建议："
    Write-Host "  & '$exe' --selftest all --window Harness --seconds 2"
    Write-Host "  日志在 $(Join-Path $Destination 'artifacts\selftest.log')"

    if (-not $NoLaunch) {
        # 用 Win32_Process.Create 启动，完全脱离当前进程树
        $result = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = "`"$exe`"" }
        if ($result.ReturnValue -eq 0) { Write-Host "`n已启动，pid=$($result.ProcessId)" -ForegroundColor Green }
        else { Write-Warning "启动失败，Win32_Process.Create 返回 $($result.ReturnValue)" }
    }
}
finally {
    Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
}
