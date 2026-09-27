#Requires -Version 5.1
<#
.SYNOPSIS
  把已发布的程序目录打成 Windows 安装包（MSI）。

.DESCRIPTION
  安装包按**用户**安装（perUser，无需管理员），默认装到
  %LocalAppData%\Programs\LaserDrawing，并建立开始菜单与桌面快捷方式；
  卸载走 Windows 的「应用和功能」，不会删除用户数据目录 %LocalAppData%\LaserDrawing。

  为什么不用 C:\Program Files：程序首次运行要在自己的目录里生成 machine.json 与 recipes.json，
  装到需要管理员权限的目录会让首次运行失败（部署说明 §3 的既有要求）。

  实现：扫描发布目录，生成 WiX 源（每个文件一个组件，组件 Id 由相对路径哈希得出，跨版本稳定），
  再调用 WiX 工具链（dotnet tool install --global wix）编出单个 MSI。

.PARAMETER PayloadDir
  已发布的程序目录，即 dist\LaserDrawing-<版本>-win-x64。

.PARAMETER Version
  版本标签，例如 0.1.0 或 0.1.0-4e146c9；MSI 的产品版本取其中的数字部分（0.1.0）。

.PARAMETER OutputPath
  输出 MSI 路径，默认与发布目录同级、同名加 .msi。

.PARAMETER Culture
  安装界面语言，默认 zh-CN。

.PARAMETER KeepWorkDir
  保留生成的 .wxs，便于排查。

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\build_installer.ps1 -PayloadDir dist\LaserDrawing-0.1.0-4e146c9-win-x64 -Version 0.1.0-4e146c9
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PayloadDir,
    [Parameter(Mandatory)][string]$Version,
    [string]$OutputPath,
    [string]$Culture = 'zh-CN',
    [switch]$KeepWorkDir
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Write-Step([string]$Message) {
    Write-Host ''
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function ConvertTo-Xml([string]$Text) { return [System.Security.SecurityElement]::Escape($Text) }

# 组件 Id 由相对路径哈希得出：文件增删不会让其它组件的 Id 漂移，升级时旧组件能被正确替换。
# （Windows PowerShell 5.1 跑在 .NET Framework 上，没有 SHA256.HashData / Convert.ToHexString。）
function Get-StableId([string]$prefix, [string]$relativePath) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($relativePath.Replace('\', '/').ToLowerInvariant())
        $hex = [System.BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '')
    } finally { $sha.Dispose() }
    return $prefix + $hex.Substring(0, 16)
}

function Resolve-Wix {
    $command = Get-Command wix -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    $candidate = Join-Path $env:USERPROFILE '.dotnet\tools\wix.exe'
    if (Test-Path $candidate) { return $candidate }
    throw '未找到 WiX 工具链。请先安装：dotnet tool install --global wix'
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not (Test-Path $PayloadDir)) { throw "找不到发布目录：$PayloadDir" }
$payload = (Resolve-Path $PayloadDir).Path
$payloadName = Split-Path $payload -Leaf

$mainExe = Join-Path $payload 'LaserDrawing.App.exe'
if (-not (Test-Path $mainExe)) { throw "发布目录里没有 LaserDrawing.App.exe：$payload" }
$icon = Join-Path $repoRoot 'src\LaserDrawing.App\Assets\LaserDrawing.ico'
if (-not (Test-Path $icon)) { throw "找不到程序图标：$icon" }

# machine.json 是每台设备各自的标定值，绝不能进安装包。
if (Test-Path (Join-Path $payload 'machine.json')) {
    throw '发布目录包含 machine.json：实机配置必须由现场首次运行生成或单独下发。'
}

# MSI 产品版本只能是数字段（最多三段），版本标签里的 git 短哈希不进 MSI 版本号。
$numeric = [regex]::Match($Version, '^\d+(\.\d+){0,3}').Value
if (-not $numeric) { throw "版本号 $Version 转不成 MSI 产品版本（需要数字开头，如 0.1.0）。" }
$segments = @($numeric.Split('.'))
while ($segments.Count -lt 3) { $segments += '0' }
$segments = @($segments[0..2])
foreach ($segment in $segments) {
    if ([int]$segment -gt 65535) { throw "版本段超出 MSI 允许范围：$numeric" }
}
$msiVersion = $segments -join '.'
if (-not $OutputPath) { $OutputPath = Join-Path (Split-Path $payload -Parent) "$payloadName.msi" }
$OutputPath = [System.IO.Path]::GetFullPath($OutputPath)

$wix = Resolve-Wix
$work = Join-Path $repoRoot ('.tmp\installer\' + $payloadName)
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force -Path $work | Out-Null

$files = @(Get-ChildItem -Path $payload -Recurse -File | Sort-Object FullName)

Write-Step "生成 WiX 源：$payloadName（MSI 版本 $msiVersion，$($files.Count) 个文件）"

# 目录树：文件按相对路径挂到树上，组件直接写在各自所属的 <Directory> 里（MSI 的经典写法）。
# 不用 <Component Subdirectory="..."> 那种写法：WiX 不会把它解析到已声明的目录上，而是另建一个
# 以目录 Id 命名的目录，装出来就是 cs → dir1B73… 这种文件夹名。
$rootNode = @{ Name = 'LaserDrawing'; Children = @{}; Files = @() }
foreach ($file in $files) {
    $relative = $file.FullName.Substring($payload.Length).TrimStart('\')
    $segments = @($relative.Split('\'))
    $node = $rootNode
    for ($index = 0; $index -lt $segments.Count - 1; $index++) {
        $segment = $segments[$index]
        if (-not $node.Children.ContainsKey($segment)) {
            $node.Children[$segment] = @{ Name = $segment; Children = @{}; Files = @() }
        }
        $node = $node.Children[$segment]
    }
    $node.Files = @($node.Files) + $file
}

$builder = [System.Text.StringBuilder]::new()
$componentIds = [System.Collections.Generic.List[string]]::new()

function Write-DirectoryContent {
    param([hashtable]$Node, [string]$Indent, [string]$RelativePrefix)
    foreach ($file in @($Node.Files | Sort-Object FullName)) {
        $relative = $file.FullName.Substring($payload.Length).TrimStart('\')
        $componentId = if ($file.FullName -eq $mainExe) { 'cmpMainExe' } else { Get-StableId 'cmp' $relative }
        $fileId = if ($file.FullName -eq $mainExe) { 'MainExecutable' } else { Get-StableId 'fil' $relative }
        $componentIds.Add($componentId)
        [void]$builder.AppendLine($Indent + '<Component Id="' + $componentId + '" Guid="*">')
        if ($file.FullName -eq $mainExe) {
            # 快捷方式挂在主程序这个文件下：MSI 建快捷方式时按“文件所属组件”判定，独立成组件
            # 、用 Target 指别的组件里的文件时实测装完不建快捷方式（装了 MSI 也不报错）。
            [void]$builder.AppendLine($Indent + '  <File Id="MainExecutable" Source="' + (ConvertTo-Xml $file.FullName) + '" KeyPath="yes">')
            [void]$builder.AppendLine($Indent + '    <Shortcut Id="StartMenuShortcutLink" Directory="AppMenuFolder" Name="三轴云台激光绘图" Description="三轴云台激光绘图软件" WorkingDirectory="INSTALLFOLDER" />')
            [void]$builder.AppendLine($Indent + '    <Shortcut Id="DesktopShortcutLink" Directory="DesktopFolder" Name="三轴云台激光绘图" Description="三轴云台激光绘图软件" WorkingDirectory="INSTALLFOLDER" />')
            [void]$builder.AppendLine($Indent + '  </File>')
        } else {
            [void]$builder.AppendLine($Indent + '  <File Id="' + $fileId + '" Source="' + (ConvertTo-Xml $file.FullName) + '" KeyPath="yes" />')
        }
        [void]$builder.AppendLine($Indent + '</Component>')
    }
    foreach ($childName in @($Node.Children.Keys | Sort-Object)) {
        $childRelative = if ($RelativePrefix) { $RelativePrefix + '\' + $childName } else { $childName }
        [void]$builder.AppendLine($Indent + '<Directory Id="' + (Get-StableId 'dir' $childRelative) + '" Name="' + (ConvertTo-Xml $childName) + '">')
        Write-DirectoryContent -Node $Node.Children[$childName] -Indent ($Indent + '  ') -RelativePrefix $childRelative
        [void]$builder.AppendLine($Indent + '</Directory>')
    }
}

[void]$builder.AppendLine('<?xml version="1.0" encoding="utf-8"?>')
[void]$builder.AppendLine('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs" xmlns:ui="http://wixtoolset.org/schemas/v4/wxs/ui">')
[void]$builder.AppendLine('  <Package Name="三轴云台激光绘图软件" Manufacturer="三轴云台激光绘图" Version="' + $msiVersion + '"')
# UpgradeCode 固定不变：升级靠它识别旧版本。改动这个 GUID 会让新包与旧安装并存。
[void]$builder.AppendLine('           UpgradeCode="8E1B7C34-5A6D-4F2E-9B71-3C0D5E7A1F42" Scope="perUser" Compressed="yes">')
[void]$builder.AppendLine('    <MajorUpgrade DowngradeErrorMessage="已安装更高版本的三轴云台激光绘图软件；请先在「应用和功能」里卸载后再安装本版本。" />')
[void]$builder.AppendLine('    <MediaTemplate EmbedCab="yes" />')
[void]$builder.AppendLine('    <Icon Id="AppIcon" SourceFile="' + (ConvertTo-Xml $icon) + '" />')
[void]$builder.AppendLine('    <Property Id="ARPPRODUCTICON" Value="AppIcon" />')
[void]$builder.AppendLine('    <ui:WixUI Id="WixUI_InstallDir" InstallDirectory="INSTALLFOLDER" />')
[void]$builder.AppendLine('')
[void]$builder.AppendLine('    <!-- 按用户安装到 %LocalAppData%\Programs\LaserDrawing：程序首次运行要在自己的目录里写')
[void]$builder.AppendLine('         machine.json 与 recipes.json，装到需要管理员权限的目录会让首次运行失败。 -->')
[void]$builder.AppendLine('    <StandardDirectory Id="LocalAppDataFolder">')
[void]$builder.AppendLine('      <Directory Id="ProgramsFolder" Name="Programs">')
[void]$builder.AppendLine('        <Directory Id="INSTALLFOLDER" Name="LaserDrawing">')
Write-DirectoryContent -Node $rootNode -Indent '          ' -RelativePrefix ''
[void]$builder.AppendLine('        </Directory>')
[void]$builder.AppendLine('      </Directory>')
[void]$builder.AppendLine('    </StandardDirectory>')
[void]$builder.AppendLine('    <StandardDirectory Id="ProgramMenuFolder">')
# 快捷方式的落点目录：真正的快捷方式挂在主程序文件下（见 Write-DirectoryContent）。
[void]$builder.AppendLine('      <Directory Id="AppMenuFolder" Name="三轴云台激光绘图软件" />')
[void]$builder.AppendLine('    </StandardDirectory>')
[void]$builder.AppendLine('    <StandardDirectory Id="DesktopFolder" />')
[void]$builder.AppendLine('')
[void]$builder.AppendLine('    <Feature Id="Main" Title="三轴云台激光绘图软件" Level="1">')
foreach ($componentId in $componentIds) {
    [void]$builder.AppendLine('      <ComponentRef Id="' + $componentId + '" />')
}
[void]$builder.AppendLine('    </Feature>')
[void]$builder.AppendLine('  </Package>')
[void]$builder.AppendLine('</Wix>')

$wxsPath = Join-Path $work 'LaserDrawing.wxs'
$builder.ToString() | Set-Content -Path $wxsPath -Encoding UTF8
$directoryCount = $files | ForEach-Object { $_.DirectoryName.Substring($payload.Length).TrimStart('\') } | Where-Object { $_ } | Sort-Object -Unique
Write-Host "    组件 $($componentIds.Count) 个（含主程序），子目录 $(@($directoryCount).Count) 个" -ForegroundColor Green

Write-Step '准备 WiX UI 扩展'
# 扩展版本必须与工具版本一致：本机缓存里可能有别的版本（例如装过 WiX v7），按版本号取才不会拿错。
# 已经在缓存里就不再去取：这一步要联网，现场或断网环境下不该因为「已装好」而失败。
$wixVersion = (& $wix --version).Trim().Split('+')[0]
Write-Host "    WiX $wixVersion" -ForegroundColor DarkGray
$extensionName = "WixToolset.UI.wixext/$wixVersion"
$installedExtensions = @(& $wix extension list -g 2>$null)
if ($installedExtensions -contains "WixToolset.UI.wixext $wixVersion") {
    Write-Host "    已缓存 $extensionName" -ForegroundColor DarkGray
} else {
    & $wix extension add -g $extensionName 2>&1 | ForEach-Object { Write-Host "    $_" -ForegroundColor DarkGray }
    if ($LASTEXITCODE -ne 0) { throw "添加 WiX UI 扩展失败（首次需要联网下载 $extensionName）。" }
}

Write-Step '编译 MSI'
$wixArguments = @(
    'build', $wxsPath,
    '-arch', 'x64',
    '-ext', 'WixToolset.UI.wixext',
    '-culture', $Culture,
    '-o', $OutputPath
)
Write-Host "    wix $($wixArguments -join ' ')" -ForegroundColor DarkGray
& $wix @wixArguments
if ($LASTEXITCODE -ne 0) { throw "MSI 编译失败（wix 退出码 $LASTEXITCODE）。" }
if (-not (Test-Path $OutputPath)) { throw "MSI 未生成：$OutputPath" }

$msiBytes = (Get-Item $OutputPath).Length
Write-Host ("    $OutputPath（{0:N1} MB）" -f ($msiBytes / 1MB)) -ForegroundColor Green

if (-not $KeepWorkDir) {
    # WiX 会在 MSI 旁边放一份调试数据库（.wixpdb）；它不是交付物，留着只会让现场多一个文件。
    $wixPdb = [System.IO.Path]::ChangeExtension($OutputPath, '.wixpdb')
    if (Test-Path $wixPdb) { Remove-Item -Force $wixPdb }
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host '安装包已生成。' -ForegroundColor Green
Write-Host "  安装包：  $OutputPath"
Write-Host "  产品版本：$msiVersion（按用户安装，默认目录 %LocalAppData%\Programs\LaserDrawing）"
