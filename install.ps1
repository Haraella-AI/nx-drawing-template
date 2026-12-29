[CmdletBinding()]
param(
    [string]$DesigncenterRoot,
    [string]$InstallRoot,
    [string]$BackupRoot,
    [switch]$SkipUserEnvironmentVariable,
    [switch]$NoPause
)

$ErrorActionPreference = 'Stop'
$script:OriginalInvocationParameters = $PSBoundParameters
$script:SkipFinalPause = $false
$script:MenuInstallCompleted = $false

$scriptRoot = $PSScriptRoot
$overlaySource = Join-Path $scriptRoot 'Designcenter2612'

function Get-NormalizedFullPath {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        return $null
    }
    $full = [IO.Path]::GetFullPath($Path.Trim().Trim('"'))
    if ($full.Length -gt 3) {
        $full = $full.TrimEnd('\', '/')
    }
    return $full
}

function Test-DesigncenterInstallation {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        return $false
    }
    try {
        $full = Get-NormalizedFullPath $Path
        if (-not (Test-Path -LiteralPath $full -PathType Container)) {
            return $false
        }
        return Test-Path -LiteralPath (Join-Path $full 'NXBIN\ugraf.exe') -PathType Leaf
    }
    catch {
        return $false
    }
}

function Find-DesigncenterInstallation {
    param([string]$ExplicitPath)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        if (Test-DesigncenterInstallation $ExplicitPath) {
            return @{
                Path = Get-NormalizedFullPath $ExplicitPath
                Source = '命令行参数 -DesigncenterRoot'
            }
        }
        throw "指定的 Designcenter 安装目录无效（未找到 NXBIN\ugraf.exe）：$ExplicitPath"
    }

    $candidates = New-Object System.Collections.ArrayList

    if ($env:UGII_BASE_DIR) {
        [void]$candidates.Add(@{ Path = $env:UGII_BASE_DIR; Source = '环境变量 UGII_BASE_DIR' })
    }

    $registryKeys = @(
        'HKLM:\SOFTWARE\Siemens\Designcenter 2612',
        'HKLM:\SOFTWARE\WOW6432Node\Siemens\Designcenter 2612',
        'HKCU:\SOFTWARE\Siemens\Designcenter 2612'
    )
    foreach ($key in $registryKeys) {
        if (-not (Test-Path -LiteralPath $key)) {
            continue
        }
        $item = Get-Item -LiteralPath $key
        foreach ($valueName in @('UGII_BASE_DIR', 'INSTALLDIR', '')) {
            try {
                $value = $item.GetValue($valueName, $null)
            }
            catch {
                $value = $null
            }
            if ($value) {
                $label = if ($valueName) { $valueName } else { '(默认)' }
                [void]$candidates.Add(@{
                    Path = [string]$value
                    Source = "注册表 $key [$label]"
                })
            }
        }
    }

    # 环境变量没有或失效时，再从常见安装父目录兜底查找。
    [void]$candidates.Add(@{
        Path = 'C:\Program Files\Siemens\Designcenter2612'
        Source = '默认安装目录'
    })

    $seen = @{}
    foreach ($candidate in $candidates) {
        $full = Get-NormalizedFullPath $candidate.Path
        if (-not $full -or $seen.ContainsKey($full.ToLowerInvariant())) {
            continue
        }
        $seen[$full.ToLowerInvariant()] = $true
        if (Test-DesigncenterInstallation $full) {
            return @{ Path = $full; Source = $candidate.Source }
        }
    }

    throw @'
无法自动获取 Designcenter 2612 安装目录。
已检查环境变量 UGII_BASE_DIR、注册表 Siemens\Designcenter 2612 和默认安装目录，但都没有找到有效的 NXBIN\ugraf.exe。
可用 -DesigncenterRoot 显式指定安装目录，例如：
  .\install_all.ps1 -DesigncenterRoot 'C:\Program Files\Siemens\Designcenter2612'
'@
}

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Test-CanWriteDirectory {
    param([string]$Path)

    # 路径尚不存在时，测试最近的已存在父目录能否创建文件。
    $dir = Get-NormalizedFullPath $Path
    while ($dir -and -not (Test-Path -LiteralPath $dir -PathType Container)) {
        $parent = Split-Path -Parent $dir
        if (-not $parent -or $parent -eq $dir) {
            return $false
        }
        $dir = $parent
    }
    if (-not $dir) {
        return $false
    }

    $probe = Join-Path $dir ('.install_all_probe_' + [Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        $stream = [IO.File]::Open($probe, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        $stream.Dispose()
        [IO.File]::Delete($probe)
        return $true
    }
    catch {
        return $false
    }
    finally {
        if (Test-Path -LiteralPath $probe) {
            Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue
        }
    }
}

function ConvertTo-QuotedProcessArgument {
    param([string]$Value)
    if ($Value -notmatch '[\s"]') {
        return $Value
    }
    $escaped = $Value -replace '(\\*)"', '$1$1\"'
    $escaped = $escaped -replace '(\\+)$', '$1$1'
    return '"' + $escaped + '"'
}

function Restart-Elevated {
    # 已在提权后的子进程中暂停并展示结果；原进程不再暂停第二次。
    $script:SkipFinalPause = $true
    $arguments = New-Object System.Collections.ArrayList
    foreach ($part in @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File')) {
        [void]$arguments.Add($part)
    }
    [void]$arguments.Add((ConvertTo-QuotedProcessArgument $PSCommandPath))

    foreach ($entry in $script:OriginalInvocationParameters.GetEnumerator()) {
        $value = $entry.Value
        if ($value -is [switch]) {
            if ($value.IsPresent) {
                [void]$arguments.Add('-' + $entry.Key)
            }
        }
        else {
            [void]$arguments.Add('-' + $entry.Key)
            [void]$arguments.Add((ConvertTo-QuotedProcessArgument ([string]$value)))
        }
    }

    $hostExe = (Get-Process -Id $PID).Path
    $argumentLine = $arguments -join ' '
    Write-Host 'Designcenter 安装目录需要管理员权限，正在请求 UAC 提权...' -ForegroundColor Yellow
    try {
        $process = Start-Process -FilePath $hostExe -ArgumentList $argumentLine -Verb RunAs -Wait -PassThru -WorkingDirectory $scriptRoot
        return $process.ExitCode
    }
    catch {
        Write-Host ('未能提升权限：' + $_.Exception.Message) -ForegroundColor Red
        Write-Host '请右键 PowerShell 选择“以管理员身份运行”，再执行本脚本。' -ForegroundColor Yellow
        if (-not $NoPause) {
            Read-Host '按 Enter 键退出' | Out-Null
        }
        return 1
    }
}

function New-BackupRunDirectory {
    param([string]$Root)

    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
    $runDir = Join-Path $Root ('install_' + $stamp)
    $suffix = 1
    while (Test-Path -LiteralPath $runDir) {
        $runDir = Join-Path $Root ('install_' + $stamp + '_' + $suffix)
        $suffix++
    }
    $payloadRoot = Join-Path $runDir 'Designcenter2612'
    New-Item -ItemType Directory -Path $payloadRoot -Force | Out-Null
    return @{ RunDirectory = $runDir; PayloadRoot = $payloadRoot }
}

function Clear-ReadOnlyAttribute {
    param([string]$Path)
    $attributes = [IO.File]::GetAttributes($Path)
    if (($attributes -band [IO.FileAttributes]::ReadOnly) -eq [IO.FileAttributes]::ReadOnly) {
        [IO.File]::SetAttributes($Path, [IO.FileAttributes]($attributes -bxor [IO.FileAttributes]::ReadOnly))
    }
}

function Install-GCAttributeSyncMenu {
    param(
        [string]$RequestedInstallRoot,
        [switch]$SkipEnvironment
    )

    # 菜单定制包中的两个源文件；使用 MenuScript 要求的 application/startup 结构。
    $attributePackageRoot = Join-Path $scriptRoot 'GC_Attribute_Sync'
    $sourceScript = Join-Path $attributePackageRoot 'application\sync_gc_attributes_master_to_drawing.py'
    $sourceMenu = Join-Path $attributePackageRoot 'startup\gc_attr_sync.men'
    $scriptName = 'sync_gc_attributes_master_to_drawing.py'
    $menuName = 'gc_attr_sync.men'

    if (-not (Test-Path -LiteralPath $sourceScript -PathType Leaf)) {
        throw "未找到同步脚本：$sourceScript"
    }
    if (-not (Test-Path -LiteralPath $sourceMenu -PathType Leaf)) {
        throw "未找到菜单文件：$sourceMenu"
    }

    $persistedRoot = [Environment]::GetEnvironmentVariable('UGII_USER_DIR', 'User')
    $targetRoot = $RequestedInstallRoot
    if (-not $targetRoot) {
        if ($persistedRoot) {
            $targetRoot = $persistedRoot
        }
        elseif ($env:UGII_USER_DIR) {
            $targetRoot = $env:UGII_USER_DIR
        }
        else {
            $targetRoot = Join-Path $env:LOCALAPPDATA 'Siemens\Designcenter2612\UserCustomization'
        }
    }

    $targetRoot = Get-NormalizedFullPath $targetRoot
    $persistedFull = if ($persistedRoot) { Get-NormalizedFullPath $persistedRoot } else { $null }
    if (-not $SkipEnvironment -and $persistedFull -and ($persistedFull -ne $targetRoot)) {
        throw @"
检测到用户环境变量 UGII_USER_DIR 已指向其他目录：
  $persistedFull
为避免破坏现有定制，安装已停止。
如要安装到现有目录，请不要传 -InstallRoot；
如仅测试独立目录，请同时传 -SkipUserEnvironmentVariable。
"@
    }

    $applicationDir = Join-Path $targetRoot 'application'
    $startupDir = Join-Path $targetRoot 'startup'
    New-Item -ItemType Directory -Path $applicationDir, $startupDir -Force | Out-Null

    # 文件名中不能有空格，因为 MenuScript 的 ACTIONS 以空格分隔动作。
    Copy-Item -LiteralPath $sourceScript -Destination (Join-Path $applicationDir $scriptName) -Force
    Copy-Item -LiteralPath $sourceMenu -Destination (Join-Path $startupDir $menuName) -Force

    $environmentChanged = $false
    if (-not $SkipEnvironment) {
        if ($persistedFull -ne $targetRoot) {
            [Environment]::SetEnvironmentVariable('UGII_USER_DIR', $targetRoot, 'User')
            $environmentChanged = $true
        }
    }

    # 只影响当前 PowerShell 进程；新启动的 DC 会读取已保存的用户环境变量。
    $env:UGII_USER_DIR = $targetRoot

    Write-Host '已安装 GC 属性同步菜单：'
    Write-Host "  菜单：$startupDir\$menuName"
    Write-Host "  脚本：$applicationDir\$scriptName"
    Write-Host "  UGII_USER_DIR：$targetRoot"
    if ($SkipEnvironment) {
        Write-Host '  未写入用户环境变量（-SkipUserEnvironmentVariable）。'
    }
    elseif ($environmentChanged) {
        Write-Host '  已为新启动的 DC 保存用户环境变量。'
    }
    else {
        Write-Host '  现有 UGII_USER_DIR 已指向该目录，无需改变用户环境变量。'
    }
}

function Invoke-InstallAll {
    if (-not (Test-Path -LiteralPath $overlaySource -PathType Container)) {
        throw "未找到覆盖源目录：$overlaySource"
    }
    $overlaySource = Get-NormalizedFullPath $overlaySource

    $detected = Find-DesigncenterInstallation -ExplicitPath $DesigncenterRoot
    $designRoot = $detected.Path
    if ($designRoot.Equals($overlaySource, [StringComparison]::OrdinalIgnoreCase)) {
        throw "覆盖源目录和 Designcenter 安装目录不能是同一个目录：$designRoot"
    }

    if (-not $BackupRoot) {
        $BackupRoot = Join-Path $scriptRoot 'backup'
    }
    $BackupRoot = Get-NormalizedFullPath $BackupRoot

    Write-Host "Designcenter 安装目录：$designRoot"
    Write-Host "  检测依据：$($detected.Source)"
    Write-Host "Designcenter2612 覆盖源：$overlaySource"
    Write-Host "备份根目录：$BackupRoot"

    # 覆盖 Program Files 等受保护目录时自动提权；测试/可写目录不弹 UAC。
    $canWriteInstall = Test-CanWriteDirectory $designRoot
    $canWriteBackup = Test-CanWriteDirectory $BackupRoot
    if ((-not $canWriteInstall -or -not $canWriteBackup) -and -not (Test-IsAdministrator)) {
        return Restart-Elevated
    }
    if (-not $canWriteInstall) {
        throw "当前权限仍无法写入 Designcenter 安装目录：$designRoot"
    }
    if (-not $canWriteBackup) {
        throw "当前权限无法在 backup 中创建备份：$BackupRoot"
    }

    # 运行中的 DC 可能占用模板或配置；在修改任何内容前提示退出。
    $runningDesigncenter = @(Get-Process -Name ugraf -ErrorAction SilentlyContinue)
    if ($runningDesigncenter.Count -gt 0) {
        $processIds = ($runningDesigncenter | Select-Object -ExpandProperty Id) -join ', '
        throw "检测到 Designcenter 正在运行（进程 ugraf，PID：$processIds）。请完全退出 DC2612 后再运行本脚本。"
    }

    $sourceFiles = @(Get-ChildItem -LiteralPath $overlaySource -Recurse -File -Force)
    if ($sourceFiles.Count -eq 0) {
        throw "覆盖源目录为空：$overlaySource"
    }

    # ------------------------------------------------------------------
    # 第一部分：直接安装 GC 属性同步脚本和自定义菜单（原独立安装器逻辑已内联）。
    # ------------------------------------------------------------------
    Write-Host ''
    Write-Host '[1/2] 安装 GC 属性同步菜单...' -ForegroundColor Cyan
    Install-GCAttributeSyncMenu -RequestedInstallRoot $InstallRoot `
        -SkipEnvironment:$SkipUserEnvironmentVariable
    $script:MenuInstallCompleted = $true

    # ------------------------------------------------------------------
    # 第二部分：备份并覆盖 Designcenter2612。
    # ------------------------------------------------------------------
    Write-Host ''
    Write-Host '[2/2] 备份并覆盖 Designcenter2612...' -ForegroundColor Cyan

    $plan = New-Object System.Collections.ArrayList
    foreach ($file in $sourceFiles) {
        $relativePath = $file.FullName.Substring($overlaySource.Length + 1)
        $destination = Join-Path $designRoot $relativePath
        $sourceHash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash

        if ([IO.File]::Exists($destination)) {
            $existingHash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
            if ($existingHash -eq $sourceHash) {
                $action = 'Unchanged'
            }
            else {
                $action = 'Overwrite'
            }
            $entry = [pscustomobject]@{
                RelativePath = $relativePath
                Source = $file.FullName
                Destination = $destination
                Action = $action
                SourceSha256 = $sourceHash
                OriginalSha256 = $existingHash
                OriginalAttributes = [IO.File]::GetAttributes($destination)
                SourceAttributes = [IO.File]::GetAttributes($file.FullName)
            }
        }
        else {
            $entry = [pscustomobject]@{
                RelativePath = $relativePath
                Source = $file.FullName
                Destination = $destination
                Action = 'Add'
                SourceSha256 = $sourceHash
                OriginalSha256 = $null
                OriginalAttributes = $null
                SourceAttributes = [IO.File]::GetAttributes($file.FullName)
            }
        }
        [void]$plan.Add($entry)
    }

    $overwrites = @($plan | Where-Object { $_.Action -eq 'Overwrite' })
    $additions = @($plan | Where-Object { $_.Action -eq 'Add' })
    $unchanged = @($plan | Where-Object { $_.Action -eq 'Unchanged' })

    Write-Host ("待处理：共 {0} 个源文件；覆盖已有 {1}，新增 {2}，内容相同跳过 {3}。" -f `
        $plan.Count, $overwrites.Count, $additions.Count, $unchanged.Count)

    $backupRunDirectory = $null
    $backupPayloadRoot = $null
    $manifestPath = $null

    if ($overwrites.Count -gt 0) {
        if (-not (Test-Path -LiteralPath $BackupRoot -PathType Container)) {
            New-Item -ItemType Directory -Path $BackupRoot -Force | Out-Null
        }
        $backupRun = New-BackupRunDirectory -Root $BackupRoot
        $backupRunDirectory = $backupRun.RunDirectory
        $backupPayloadRoot = $backupRun.PayloadRoot

        Write-Host "正在备份将被覆盖的 $($overwrites.Count) 个文件到：$backupRunDirectory"
        $manifestRows = New-Object System.Collections.ArrayList
        foreach ($item in $overwrites) {
            $backupFile = Join-Path $backupPayloadRoot $item.RelativePath
            $backupParent = Split-Path -Parent $backupFile
            if (-not (Test-Path -LiteralPath $backupParent -PathType Container)) {
                New-Item -ItemType Directory -Path $backupParent -Force | Out-Null
            }
            Copy-Item -LiteralPath $item.Destination -Destination $backupFile -Force
            $backupHash = (Get-FileHash -LiteralPath $backupFile -Algorithm SHA256).Hash
            if ($backupHash -ne $item.OriginalSha256) {
                throw "备份校验失败：$($item.RelativePath)。尚未修改安装目录。"
            }
            [void]$manifestRows.Add([pscustomobject]@{
                RelativePath = $item.RelativePath
                OriginalSha256 = $item.OriginalSha256
                ReplacementSha256 = $item.SourceSha256
                OriginalAttributes = [string]$item.OriginalAttributes
                BackupFile = 'Designcenter2612\' + $item.RelativePath
                BackupTime = (Get-Date).ToString('o')
            })
        }
        $manifestPath = Join-Path $backupRunDirectory 'manifest.csv'
        $manifestRows | Export-Csv -LiteralPath $manifestPath -Encoding UTF8
        Write-Host '备份完成，全部备份文件已通过 SHA-256 校验。' -ForegroundColor Green
    }
    else {
        Write-Host '没有已有文件需要覆盖，因此无需新建本次备份。'
    }

    # 所有备份均成功后才开始改动目标；失败时按备份回滚。
    $touched = New-Object System.Collections.ArrayList
    $rollbackErrors = New-Object System.Collections.ArrayList
    try {
        foreach ($item in @($plan | Where-Object { $_.Action -ne 'Unchanged' })) {
            $destination = $item.Destination
            $destinationParent = Split-Path -Parent $destination
            if (-not (Test-Path -LiteralPath $destinationParent -PathType Container)) {
                New-Item -ItemType Directory -Path $destinationParent -Force | Out-Null
            }

            # 先登记，再改动：即使复制中途失败，也把这个路径纳入回滚。
            [void]$touched.Add($item)
            if ($item.Action -eq 'Overwrite' -and [IO.File]::Exists($destination)) {
                # 安装目录里的原有文件常带 ReadOnly 属性。
                Clear-ReadOnlyAttribute $destination
            }
            Copy-Item -LiteralPath $item.Source -Destination $destination -Force
            [IO.File]::SetAttributes($destination, $item.SourceAttributes)

            $finalHash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
            if ($finalHash -ne $item.SourceSha256) {
                throw "覆盖后的 SHA-256 校验失败：$($item.RelativePath)"
            }
            if ($item.Action -eq 'Overwrite') {
                Write-Host ("  已覆盖（原文件已备份）：{0}" -f $item.RelativePath)
            }
            else {
                Write-Host ("  已新增：{0}" -f $item.RelativePath)
            }
        }
    }
    catch {
        $copyError = $_
        Write-Host '覆盖过程中失败，正在回滚已改动的文件...' -ForegroundColor Yellow
        for ($index = $touched.Count - 1; $index -ge 0; $index--) {
            $item = $touched[$index]
            try {
                if ($item.Action -eq 'Overwrite') {
                    $backupFile = Join-Path $backupPayloadRoot $item.RelativePath
                    if (-not (Test-Path -LiteralPath $backupFile -PathType Leaf)) {
                        throw "找不到回滚备份文件：$backupFile"
                    }
                    if ([IO.File]::Exists($item.Destination)) {
                        Clear-ReadOnlyAttribute $item.Destination
                    }
                    Copy-Item -LiteralPath $backupFile -Destination $item.Destination -Force
                    [IO.File]::SetAttributes($item.Destination, $item.OriginalAttributes)
                    $restoredHash = (Get-FileHash -LiteralPath $item.Destination -Algorithm SHA256).Hash
                    if ($restoredHash -ne $item.OriginalSha256) {
                        throw '回滚后的文件哈希与原文件不一致。'
                    }
                    Write-Host ("  已恢复原文件：{0}" -f $item.RelativePath)
                }
                elseif ([IO.File]::Exists($item.Destination)) {
                    Clear-ReadOnlyAttribute $item.Destination
                    Remove-Item -LiteralPath $item.Destination -Force
                    Write-Host ("  已删除新增文件：{0}" -f $item.RelativePath)
                }
            }
            catch {
                [void]$rollbackErrors.Add(($item.RelativePath + '：' + $_.Exception.Message))
            }
        }

        if ($rollbackErrors.Count -gt 0) {
            throw ("覆盖失败，且以下文件回滚失败：`n" + ($rollbackErrors -join "`n") + `
                "`n请从备份手动恢复：$backupRunDirectory`n原始错误：" + $copyError.Exception.Message)
        }
        throw ("覆盖失败，已从备份完整回滚。`n备份位置：$backupRunDirectory`n原始错误：" + $copyError.Exception.Message)
    }

    Write-Host ''
    Write-Host '安装完成。' -ForegroundColor Green
    Write-Host ("  GC 属性同步菜单：已安装（请完全退出并重启 DC2612 后生效）")
    Write-Host ("  Designcenter2612：覆盖 {0} 个，新增 {1} 个，跳过相同 {2} 个" -f `
        $overwrites.Count, $additions.Count, $unchanged.Count)
    if ($backupRunDirectory) {
        Write-Host ("  覆盖前备份：{0} 个文件，位于 {1}" -f $overwrites.Count, $backupRunDirectory)
        Write-Host ("  备份清单：{0}" -f $manifestPath)
    }
    else {
        Write-Host '  本次无需备份。'
    }
    Write-Host '下一步：完全退出并重新启动 Designcenter 2612。'
    return 0
}

$exitCode = 1
try {
    $exitCode = Invoke-InstallAll
}
catch {
    Write-Host ''
    Write-Host ('安装失败：' + $_.Exception.Message) -ForegroundColor Red
    if ($script:MenuInstallCompleted) {
        Write-Host '提示：GC 属性同步菜单已写入用户定制目录；Designcenter2612 覆盖步骤失败，未成功保留的改动已回滚。' -ForegroundColor Yellow
    }
    $exitCode = 1
}

if (-not $NoPause -and -not $script:SkipFinalPause) {
    Write-Host ''
    Read-Host '按 Enter 键退出' | Out-Null
}
exit $exitCode
