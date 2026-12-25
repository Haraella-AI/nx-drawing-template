[CmdletBinding()]
param(
    [string]$InstallRoot,
    [switch]$SkipUserEnvironmentVariable
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$sourceScript = Join-Path $repoRoot 'scripts\sync_gc_attributes_master_to_drawing.py'
$sourceMenu = Join-Path $PSScriptRoot 'startup\gc_attr_sync.men'
$scriptName = 'sync_gc_attributes_master_to_drawing.py'
$menuName = 'gc_attr_sync.men'

if (-not (Test-Path -LiteralPath $sourceScript -PathType Leaf)) {
    throw "未找到同步脚本：$sourceScript"
}
if (-not (Test-Path -LiteralPath $sourceMenu -PathType Leaf)) {
    throw "未找到菜单文件：$sourceMenu"
}

$persistedRoot = [Environment]::GetEnvironmentVariable('UGII_USER_DIR', 'User')
if (-not $InstallRoot) {
    if ($persistedRoot) {
        $InstallRoot = $persistedRoot
    }
    elseif ($env:UGII_USER_DIR) {
        $InstallRoot = $env:UGII_USER_DIR
    }
    else {
        $InstallRoot = Join-Path $env:LOCALAPPDATA 'Siemens\Designcenter2612\UserCustomization'
    }
}

$InstallRoot = [IO.Path]::GetFullPath($InstallRoot)
$persistedFull = if ($persistedRoot) { [IO.Path]::GetFullPath($persistedRoot).TrimEnd('\') } else { $null }
$targetFull = $InstallRoot.TrimEnd('\')

if (-not $SkipUserEnvironmentVariable -and $persistedFull -and ($persistedFull -ne $targetFull)) {
    throw @"
检测到用户环境变量 UGII_USER_DIR 已指向其他目录：
  $persistedFull
为避免破坏现有定制，安装已停止。
如要安装到现有目录，请不要传 -InstallRoot；
如仅测试独立目录，请同时加 -SkipUserEnvironmentVariable。
"@
}

$applicationDir = Join-Path $InstallRoot 'application'
$startupDir = Join-Path $InstallRoot 'startup'
New-Item -ItemType Directory -Path $applicationDir, $startupDir -Force | Out-Null

# 文件名中不能有空格，因为 MenuScript 的 ACTIONS 以空格分隔动作。
Copy-Item -LiteralPath $sourceScript -Destination (Join-Path $applicationDir $scriptName) -Force
Copy-Item -LiteralPath $sourceMenu -Destination (Join-Path $startupDir $menuName) -Force

$environmentChanged = $false
if (-not $SkipUserEnvironmentVariable) {
    if ($persistedFull -ne $targetFull) {
        [Environment]::SetEnvironmentVariable('UGII_USER_DIR', $InstallRoot, 'User')
        $environmentChanged = $true
    }
}

# 只影响本次 PowerShell 进程；新启动的 DC 需读取已保存的用户环境变量。
$env:UGII_USER_DIR = $InstallRoot

Write-Output '已安装 GC 属性同步菜单：'
Write-Output "  菜单：$startupDir\$menuName"
Write-Output "  脚本：$applicationDir\$scriptName"
Write-Output "  UGII_USER_DIR：$InstallRoot"
if ($SkipUserEnvironmentVariable) {
    Write-Output '  未写入用户环境变量（-SkipUserEnvironmentVariable）。'
}
elseif ($environmentChanged) {
    Write-Output '  已为新启动的 DC 保存用户环境变量。'
}
else {
    Write-Output '  现有 UGII_USER_DIR 已指向该目录，无需改变用户环境变量。'
}

Write-Output ''
Write-Output '请完全退出并重新启动 Designcenter 2612。'
Write-Output '启动后主菜单栏会出现“GC 属性同步”，其下为“同步属性（主模型到图纸）”。'
Write-Output '打开并显示主模型图纸、保持主模型已加载后，点击该菜单项即可执行。'
