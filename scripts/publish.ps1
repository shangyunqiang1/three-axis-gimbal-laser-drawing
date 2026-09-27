#Requires -Version 5.1
<#
.SYNOPSIS
  生成三轴云台激光绘图软件的可交付发布包（Windows x64）。

.DESCRIPTION
  步骤：
    1. 可选：跑全量测试作为发布门禁（默认跑）。
    2. dotnet publish 发布 LaserDrawing.App（默认自包含，目标机无需预装 .NET）。
    3. 把两个现场诊断工具（HardwareProbe / TrajectoryCli）发布到同一目录，
       与主程序共用同一份运行时和控制器原生 DLL。
    4. 复制 doc\测试样例 下的 DXF 样例（自定义图案导入用）到包的 测试样例 目录。
    5. 校验发布产物完整性（主程序、原生 DLL、配置模板、数据库原生库、测试样例）。
    6. 生成 build-info.txt 并压缩为 dist\LaserDrawing-<版本>-win-x64.zip。

.PARAMETER Configuration
  发布配置，默认 Release。

.PARAMETER FrameworkDependent
  发布为框架依赖（体积小，目标机需预装 .NET 8 Desktop Runtime），默认自包含。

.PARAMETER SkipTests
  跳过测试门禁（仅用于应急重打包；正常发布不要跳过）。

.PARAMETER NoZip
  只生成发布目录，不压缩。

.PARAMETER SkipTools
  不发布两个诊断工具，只发布主程序。

.PARAMETER SkipInstaller
  不生成安装包（MSI）。默认会调 scripts\build_installer.ps1 生成，需要 WiX v5：
  dotnet tool install --global wix --version 5.*。

.PARAMETER OutputRoot
  输出根目录（相对仓库根），默认 dist。

.PARAMETER Version
  版本号标签，默认取 Directory.Build.props 的产品版本号（唯一来源）加 git 短哈希，
  例如 0.1.0-1a2b3c4。

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\publish.ps1

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -FrameworkDependent -SkipTests
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [switch]$FrameworkDependent,
    [switch]$SkipTests,
    [switch]$NoZip,
    [switch]$SkipTools,
    [switch]$SkipInstaller,
    [string]$OutputRoot = 'dist',
    [string]$Version
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Write-Step([string]$Message) {
    Write-Host ''
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Invoke-Dotnet([string]$Description, [string[]]$Arguments) {
    Write-Host "    dotnet $($Arguments -join ' ')" -ForegroundColor DarkGray
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Description 失败（dotnet 退出码 $LASTEXITCODE）。"
    }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$appProject = Join-Path $repoRoot 'src\LaserDrawing.App\LaserDrawing.App.csproj'
$solution = Join-Path $repoRoot 'LaserDrawing.sln'
$toolProjects = @(
    (Join-Path $repoRoot 'tools\LaserDrawing.HardwareProbe\LaserDrawing.HardwareProbe.csproj'),
    (Join-Path $repoRoot 'tools\LaserDrawing.TrajectoryCli\LaserDrawing.TrajectoryCli.csproj')
)
$nativeLibraries = @(
    (Join-Path $repoRoot 'doc\库文件\zauxdll.dll'),
    (Join-Path $repoRoot 'doc\库文件\zmotion.dll')
)
$gearCalculator = Join-Path $repoRoot 'artifacts\servo-electronic-gear-calculator.html'
# 随包下发的自定义图案导入测试样例（DXF 与说明）。现场可用它们验证导入链路，不必回仓库取文件。
$sampleSource = Join-Path $repoRoot 'doc\测试样例'

if (-not (Test-Path $appProject)) { throw "未找到主程序工程：$appProject" }

# 产品版本号唯一来源：Directory.Build.props 的 <Version>。发布包名、build-info 与程序集信息同源，
# 现场报障时页头显示的版本号能直接对上发布包目录名。
function Get-ProductVersion([string]$PropsPath) {
    if (-not (Test-Path $PropsPath)) { throw "未找到版本定义文件：$PropsPath" }
    $match = [regex]::Match((Get-Content -Path $PropsPath -Raw), '<Version>\s*([^<\s]+)\s*</Version>')
    if (-not $match.Success) { throw "$PropsPath 中缺少 <Version>，无法确定产品版本号。" }
    return $match.Groups[1].Value
}

# 版本标签：优先用调用方给定值，否则用产品版本号 + git 短哈希。
if (-not $Version) {
    $Version = Get-ProductVersion (Join-Path $repoRoot 'Directory.Build.props')
    $git = Get-Command git -ErrorAction SilentlyContinue
    if ($git) {
        $hash = & $git.Source -C $repoRoot rev-parse --short HEAD 2>$null
        if ($LASTEXITCODE -eq 0 -and $hash) { $Version = "$Version-$hash" }
    }
}

$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
$flavor = if ($FrameworkDependent) { 'framework-dependent' } else { 'self-contained' }
$stageName = "LaserDrawing-$Version-win-x64"
$stageRoot = Join-Path $repoRoot $OutputRoot
$stage = Join-Path $stageRoot $stageName

# 只清理发布目录，且必须落在仓库内，避免误删。
if (Test-Path $stage) {
    $resolvedStage = (Resolve-Path $stage).Path
    if (-not $resolvedStage.StartsWith($repoRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "拒绝清理仓库外的目录：$resolvedStage"
    }
    Write-Step "清理旧的发布目录 $resolvedStage"
    Remove-Item -Recurse -Force $resolvedStage
}
New-Item -ItemType Directory -Force -Path $stage | Out-Null

$testSummary = '未执行（-SkipTests）'
if (-not $SkipTests) {
    Write-Step "跑测试门禁：$Configuration"
    # 与 .zcode/plans 中记录的验证命令一致：测试不需要 apphost，避免与其后发布产物互相锁文件。
    Invoke-Dotnet '测试门禁' @('test', $solution, '-c', $Configuration, '-p:UseAppHost=false', '--nologo')
    $testSummary = "通过（$Configuration）"
}

Write-Step "发布主程序到 $stage（$flavor, win-x64, Platform=x64）"
Invoke-Dotnet '主程序发布' @(
    'publish', $appProject,
    '-c', $Configuration,
    '-r', 'win-x64',
    '--self-contained', $selfContained,
    '-p:Platform=x64',
    # 调试符号内嵌进程序集：发布目录不留散落的 .pdb，同时保留可诊断的堆栈行号。
    '-p:DebugType=embedded',
    '--nologo',
    '-o', $stage
)

if (-not $SkipTools) {
    Write-Step '发布现场诊断工具（与主程序同目录，共用运行时与原生 DLL）'
    foreach ($tool in $toolProjects) {
        if (-not (Test-Path $tool)) { throw "未找到工具工程：$tool" }
        Invoke-Dotnet "发布 $(Split-Path $tool -Leaf)" @(
            'publish', $tool,
            '-c', $Configuration,
            '-r', 'win-x64',
            '--self-contained', $selfContained,
            '-p:Platform=x64',
            '-p:DebugType=embedded',
            '--nologo',
            '-o', $stage
        )
    }
}

Write-Step '复制现场辅助工具'
if (-not (Test-Path $gearCalculator)) {
    throw "缺少伺服电子齿轮计算器：$gearCalculator"
}
Copy-Item $gearCalculator (Join-Path $stage 'servo-electronic-gear-calculator.html') -Force

Write-Step '复制测试样例（自定义图案导入用）'
if (-not (Test-Path $sampleSource)) { throw "缺少测试样例目录：$sampleSource" }
$sampleStage = Join-Path $stage '测试样例'
New-Item -ItemType Directory -Force -Path $sampleStage | Out-Null
$samples = @(Get-ChildItem -Path $sampleSource -Filter '*.dxf' -File | Sort-Object Name)
if ($samples.Count -eq 0) { throw "测试样例目录里没有 .dxf 文件：$sampleSource" }
Copy-Item -Path (Join-Path $sampleSource '*.dxf') -Destination $sampleStage -Force
$sampleReadme = Join-Path $sampleSource 'README.md'
if (Test-Path $sampleReadme) {
    Copy-Item $sampleReadme (Join-Path $sampleStage 'README.md') -Force
} else {
    Write-Warning "未找到 $sampleReadme，发布包内的样例没有说明文件。"
}
Write-Host ("    样例 {0} 个：{1}" -f $samples.Count, ($samples.Name -join '、')) -ForegroundColor Green

Write-Step '校验发布产物完整性'
$requiredFiles = @(
    'LaserDrawing.App.exe',
    'LaserDrawing.App.dll',
    'LaserDrawing.App.deps.json',
    'LaserDrawing.App.runtimeconfig.json',
    'LaserDrawing.Domain.dll',
    'LaserDrawing.Application.dll',
    'LaserDrawing.Device.ZMotion.dll',
    'LaserDrawing.Persistence.dll',
    'LaserDrawing.Import.dll',
    'LaserDrawing.Diagnostics.dll',
    'ACadSharp.dll',
    'Microsoft.Data.Sqlite.dll',
    'e_sqlite3.dll',
    'zauxdll.dll',
    'zmotion.dll',
    'machine.sample.json',
    'debug.settings.json',
    'servo-electronic-gear-calculator.html'
)
if (-not $SkipTools) {
    $requiredFiles += @('LaserDrawing.HardwareProbe.exe', 'LaserDrawing.TrajectoryCli.exe')
}
if (-not $FrameworkDependent) {
    $requiredFiles += @('coreclr.dll', 'hostpolicy.dll', 'PresentationFramework.dll')
}

$missing = @($requiredFiles | Where-Object { -not (Test-Path (Join-Path $stage $_)) })
if ($missing.Count -gt 0) {
    throw "发布产物缺少必需文件：`n  $($missing -join "`n  ")"
}
Write-Host "    必需文件齐全（$($requiredFiles.Count) 项）" -ForegroundColor Green

# 测试样例必须整份到位：现场按样例核对导入链路时，少一个文件就等于少一条覆盖。
$stagedSamples = @(Get-ChildItem -Path $sampleStage -Filter '*.dxf' -File)
if ($stagedSamples.Count -ne $samples.Count) {
    throw "发布包的测试样例数量不符：包内 $($stagedSamples.Count) 个，仓库 $($samples.Count) 个。"
}
Write-Host "    测试样例齐全（$($stagedSamples.Count) 个 DXF）" -ForegroundColor Green

# machine.json 必须由首次运行生成，不能随包发布（每个现场的标定值不同）。
if (Test-Path (Join-Path $stage 'machine.json')) {
    throw '发布目录不应包含 machine.json：实机配置必须由现场首次运行生成或单独下发。'
}

# 原生 DLL 必须是 x64，否则现场会以 BadImageFormatException 失败。
foreach ($native in $nativeLibraries) {
    if (-not (Test-Path $native)) { throw "缺少控制器原生库：$native" }
}
$nativeDll = Join-Path $stage 'zauxdll.dll'
$bytes = [System.IO.File]::ReadAllBytes($nativeDll)
$peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
$machine = [BitConverter]::ToUInt16($bytes, $peOffset + 4)
if ($machine -ne 0x8664) {
    throw ("zauxdll.dll 不是 x64 原生库（machine=0x{0:X4}）。" -f $machine)
}
Write-Host '    原生 DLL 为 x64' -ForegroundColor Green

# 部署说明随包下发，方便现场不用回仓库找文档。
$readmeSource = Join-Path $repoRoot '部署说明.md'
if (Test-Path $readmeSource) {
    Copy-Item $readmeSource (Join-Path $stage '部署说明.md') -Force
} else {
    Write-Warning "未找到 $readmeSource，发布包内不含部署说明。"
}

# 本次构建的可追溯信息。
$info = @(
    "版本：$Version",
    "构建时间：$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')",
    "构建配置：$Configuration | win-x64 | $flavor | Platform=x64",
    "测试门禁：$testSummary",
    "发布内容：LaserDrawing.App（上位机主程序）"
)
if (-not $SkipTools) {
    $info += "          LaserDrawing.HardwareProbe（控制器只读探测，需连接控制器）"
    $info += "          LaserDrawing.TrajectoryCli（离线轨迹校验，无需硬件）"
}
$info += '首启行为：在同目录生成 machine.json（来自 machine.sample.json），并建立本地登录账户。'
$info += '配置位置：machine.json、recipes.json 在程序目录；图案库/批次清单/访问控制/运行历史在 %LocalAppData%\LaserDrawing。'
$info += '现场工具：servo-electronic-gear-calculator.html（浏览器离线打开）。'
$info += "测试样例：测试样例\（$($samples.Count) 个 DXF 与 README.md）——操作员页「导入 CAD 图」选它们即可核对导入链路。"
$info | Set-Content -Path (Join-Path $stage 'build-info.txt') -Encoding UTF8

Write-Step '统计发布目录'
$files = Get-ChildItem -Path $stage -Recurse -File
$totalBytes = ($files | Measure-Object -Property Length -Sum).Sum
Write-Host ("    文件数 {0}，未压缩大小 {1:N1} MB" -f $files.Count, ($totalBytes / 1MB)) -ForegroundColor Green

$zipPath = $null
if (-not $NoZip) {
    Write-Step '压缩发布包'
    $zipPath = Join-Path $stageRoot "$stageName.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    $zipBytes = (Get-Item $zipPath).Length
    Write-Host ("    $zipPath（{0:N1} MB）" -f ($zipBytes / 1MB)) -ForegroundColor Green
}

# 安装包（MSI）与 zip 同源，都用这份发布目录。缺 WiX 工具链时只告警、不中断：
# 先把 zip 交出去，安装包按提示补装工具后重跑本脚本即可。
$msiPath = $null
if (-not $SkipInstaller) {
    Write-Step '生成安装包（MSI）'
    $installerScript = Join-Path $repoRoot 'scripts\build_installer.ps1'
    try {
        & powershell -ExecutionPolicy Bypass -File $installerScript -PayloadDir $stage -Version $Version
        if ($LASTEXITCODE -ne 0) { throw "build_installer.ps1 退出码 $LASTEXITCODE。" }
        $msiPath = Join-Path $stageRoot "$stageName.msi"
        if (-not (Test-Path $msiPath)) { throw "MSI 未生成：$msiPath" }
        "安装包：$([System.IO.Path]::GetFileName($msiPath))（按用户安装，无需管理员；默认目录 %LocalAppData%\Programs\LaserDrawing，附开始菜单与桌面快捷方式）" |
            Add-Content -Path (Join-Path $stage 'build-info.txt') -Encoding UTF8
    }
    catch {
        Write-Warning "安装包未生成：$($_.Exception.Message)"
        Write-Warning '安装 WiX 后重跑：dotnet tool install --global wix --version 5.*；或加 -SkipInstaller 明确跳过。'
    }
}

Write-Host ''
Write-Host '发布完成。' -ForegroundColor Green
Write-Host "  发布目录：$stage"
if ($zipPath) { Write-Host "  压缩包：  $zipPath" }
if ($msiPath) { Write-Host "  安装包：  $msiPath" }
if ($FrameworkDependent) {
    Write-Host '  注意：框架依赖发布，目标机需预装 .NET 8 Desktop Runtime（x64）。' -ForegroundColor Yellow
}
