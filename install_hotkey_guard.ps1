[CmdletBinding()]
param(
    [string]$InstallDir,
    [switch]$Uninstall,
    [switch]$Status,
    [switch]$NoAutostart,
    [switch]$NoStart,
    [switch]$NoPause,
    [string]$RunKeyPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
)

$ErrorActionPreference = 'Stop'

$scriptRoot = $PSScriptRoot
$guardName = 'DC2612HotkeyGuard'
$sourceFile = Join-Path $scriptRoot 'DC2612_Hotkey_Guard\DC2612HotkeyGuard.cs'
$defaultInstallDir = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) $guardName
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = $defaultInstallDir
}

function Resolve-FullPath {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw '路径不能为空。'
    }
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path.Trim().Trim('"'))
    if ($full.Length -gt 3) {
        $full = $full.TrimEnd('\', '/')
    }
    return $full
}

$installRoot = Resolve-FullPath $InstallDir
$installedExe = Join-Path $installRoot ($guardName + '.exe')
$logPath = Join-Path $defaultInstallDir 'guard.log'
$autostartCommand = '"' + $installedExe + '"'

function Get-CscPath {
    $candidates = @(
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return $candidate
        }
    }
    throw '未找到系统自带的 .NET Framework C# 编译器（csc.exe），无法编译快捷键屏蔽程序。'
}

function Get-GuardProcessInfo {
    param(
        [string]$ExePath,
        [switch]$OnlyMatching
    )

    $result = New-Object System.Collections.ArrayList
    foreach ($proc in @(Get-Process -Name $guardName -ErrorAction SilentlyContinue)) {
        $procPath = $null
        try {
            $procPath = $proc.Path
            if ($procPath) {
                $procPath = Resolve-FullPath $procPath
            }
        }
        catch {
            $procPath = $null
        }

        $isMatch = $false
        if ($procPath) {
            $isMatch = $procPath.Equals($ExePath, [StringComparison]::OrdinalIgnoreCase)
        }
        if (-not $OnlyMatching -or $isMatch) {
            [void]$result.Add([pscustomobject]@{
                Process = $proc
                Path = $procPath
                Matches = $isMatch
            })
        }
    }
    return @($result.ToArray())
}

function Stop-GuardAtPath {
    param([string]$ExePath)

    $matching = @(Get-GuardProcessInfo -ExePath $ExePath -OnlyMatching)
    if ($matching.Count -eq 0) {
        return 0
    }

    foreach ($item in $matching) {
        try {
            Stop-Process -Id $item.Process.Id -Force -ErrorAction Stop
        }
        catch {
            if (Get-Process -Id $item.Process.Id -ErrorAction SilentlyContinue) {
                throw
            }
        }
    }

    $deadline = (Get-Date).AddSeconds(3)
    do {
        Start-Sleep -Milliseconds 150
        $remaining = @(Get-GuardProcessInfo -ExePath $ExePath -OnlyMatching)
    } while ($remaining.Count -gt 0 -and (Get-Date) -lt $deadline)

    if ($remaining.Count -gt 0) {
        $pids = ($remaining | ForEach-Object { $_.Process.Id }) -join ', '
        throw "无法停止正在运行的快捷键屏蔽程序（PID：$pids）：$ExePath"
    }
    return $matching.Count
}

function Get-AutostartValue {
    try {
        $item = Get-ItemProperty -Path $RunKeyPath -Name $guardName -ErrorAction Stop
        return [string]$item.$guardName
    }
    catch {
        return $null
    }
}

function Set-AutostartValue {
    if (-not (Test-Path -LiteralPath $RunKeyPath)) {
        New-Item -Path $RunKeyPath -Force | Out-Null
    }
    New-ItemProperty -Path $RunKeyPath -Name $guardName -Value $autostartCommand -PropertyType String -Force | Out-Null
    $actual = Get-AutostartValue
    if ($actual -ne $autostartCommand) {
        throw "写入登录自启项后回读不一致：$RunKeyPath\$guardName"
    }
}

function Remove-AutostartValue {
    param([string]$ExpectedCommand)

    $existing = Get-AutostartValue
    if ($null -eq $existing) {
        return $false
    }
    if ($ExpectedCommand -and ($existing -ne $ExpectedCommand)) {
        return $false
    }
    Remove-ItemProperty -Path $RunKeyPath -Name $guardName -ErrorAction Stop
    return $true
}

function Build-Guard {
    param(
        [string]$Source,
        [string]$Output
    )

    $csc = Get-CscPath
    $compilerArgs = @(
        '/nologo',
        '/target:winexe',
        '/optimize+',
        '/platform:anycpu',
        ('/out:' + $Output),
        $Source
    )
    & $csc @compilerArgs
    if ($LASTEXITCODE -ne 0) {
        throw "编译快捷键屏蔽程序失败（csc 退出码 $LASTEXITCODE）。"
    }
    if (-not (Test-Path -LiteralPath $Output -PathType Leaf)) {
        throw "编译完成但未生成程序文件：$Output"
    }
}

function Show-GuardStatus {
    $all = @(Get-GuardProcessInfo -ExePath $installedExe)
    if ($all.Count -gt 0) {
        foreach ($item in $all) {
            $pathText = if ($item.Path) { $item.Path } else { '(无法读取进程路径)' }
            Write-Host ("运行中：是（PID {0}，{1}）" -f $item.Process.Id, $pathText)
        }
    }
    else {
        Write-Host '运行中：否'
    }

    $autostart = Get-AutostartValue
    if ($autostart) {
        Write-Host "登录自启：$autostart"
        if ($autostart -ne $autostartCommand) {
            Write-Host "注意：自启项指向的不是当前目录的程序（$installedExe）。" -ForegroundColor Yellow
        }
    }
    else {
        Write-Host '登录自启：未注册'
    }

    Write-Host "程序路径：$installedExe"
    Write-Host "日志路径：$logPath"
    if (Test-Path -LiteralPath $logPath -PathType Leaf) {
        Write-Host '日志末尾：'
        Get-Content -LiteralPath $logPath -Tail 5 | ForEach-Object { Write-Host "  $_" }
    }
    else {
        Write-Host '日志：尚未生成'
    }
}

function Invoke-InstallGuard {
    if (-not (Test-Path -LiteralPath $sourceFile -PathType Leaf)) {
        throw "未找到快捷键屏蔽程序源码：$sourceFile"
    }
    $sourceFull = Resolve-FullPath $sourceFile

    $allProcesses = @(Get-GuardProcessInfo -ExePath $installedExe)
    $sameProcesses = @($allProcesses | Where-Object { $_.Matches })
    $otherProcesses = @($allProcesses | Where-Object { -not $_.Matches })

    if ($otherProcesses.Count -gt 0 -and -not $NoStart) {
        $details = ($otherProcesses | ForEach-Object {
            $pathText = if ($_.Path) { $_.Path } else { '(路径未知)' }
            "PID $($_.Process.Id) $pathText"
        }) -join '；'
        throw "检测到其他目录启动的 $guardName 实例：$details。请先停止或卸载它，或使用 -NoStart 仅写入文件。"
    }

    if ($sameProcesses.Count -gt 0) {
        Write-Host '正在停止当前目录下运行的旧版本...'
        [void](Stop-GuardAtPath -ExePath $installedExe)
    }

    $tempBuildDir = Join-Path ([IO.Path]::GetTempPath()) ($guardName + '-build-' + [Guid]::NewGuid().ToString('N'))
    $tempExe = Join-Path $tempBuildDir ($guardName + '.exe')
    try {
        New-Item -ItemType Directory -Path $tempBuildDir -Force | Out-Null
        Write-Host '正在使用系统自带的 .NET Framework 编译...'
        Build-Guard -Source $sourceFull -Output $tempExe

        if (-not (Test-Path -LiteralPath $installRoot -PathType Container)) {
            New-Item -ItemType Directory -Path $installRoot -Force | Out-Null
        }
        Copy-Item -LiteralPath $tempExe -Destination $installedExe -Force

        $builtHash = (Get-FileHash -LiteralPath $tempExe -Algorithm SHA256).Hash
        $installedHash = (Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash
        if ($builtHash -ne $installedHash) {
            throw '安装后的程序文件与编译产物 SHA-256 不一致。'
        }
    }
    finally {
        Remove-Item -LiteralPath $tempBuildDir -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host "已安装程序：$installedExe"

    if ($NoAutostart) {
        Write-Host '已跳过登录自启（-NoAutostart）。'
    }
    else {
        Set-AutostartValue
        Write-Host "已写入登录自启：$RunKeyPath\$guardName"
    }

    $runningPids = @()
    if ($NoStart) {
        Write-Host '已跳过启动（-NoStart）。'
        if ($otherProcesses.Count -gt 0) {
            Write-Host '提示：检测到其他目录的实例仍在运行，新安装的文件尚未启动。' -ForegroundColor Yellow
        }
    }
    else {
        Write-Host '正在启动快捷键屏蔽程序...'
        $started = Start-Process -FilePath $installedExe -WindowStyle Hidden -PassThru
        $deadline = (Get-Date).AddSeconds(4)
        do {
            Start-Sleep -Milliseconds 150
            $running = @(Get-GuardProcessInfo -ExePath $installedExe -OnlyMatching)
            if ($running.Count -gt 0) {
                $runningPids = @($running | ForEach-Object { $_.Process.Id })
                break
            }
            if ($started.HasExited) {
                break
            }
        } while ((Get-Date) -lt $deadline)

        if ($runningPids.Count -eq 0) {
            $exitText = ''
            if ($started.HasExited) {
                $exitText = "（启动进程已退出，退出码 $($started.ExitCode)）"
            }
            throw "程序已安装，但启动验证失败$exitText。请查看日志：$logPath"
        }
        Write-Host ("程序已启动：PID {0}" -f ($runningPids -join ', '))
    }

    Write-Host ''
    Write-Host '安装完成。' -ForegroundColor Green
    Write-Host '行为：仅在 Designcenter 2612 位于前台时处理 Ctrl+Space，切换微软拼音中英文状态，不打开搜索；其他窗口不受影响。'
    Write-Host '使用鼠标仍然可以点击 Designcenter 右上角的搜索框。'
    Write-Host "日志：$logPath"
    Write-Host "卸载命令：powershell -NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Uninstall"
}

function Invoke-UninstallGuard {
    $stopped = Stop-GuardAtPath -ExePath $installedExe
    $removed = Remove-AutostartValue -ExpectedCommand $autostartCommand

    if ($stopped -gt 0) {
        Write-Host "已停止正在运行的快捷键屏蔽程序（$stopped 个进程）。"
    }
    else {
        Write-Host '当前目录下没有正在运行的快捷键屏蔽程序。'
    }
    if ($removed) {
        Write-Host "已删除登录自启项：$RunKeyPath\$guardName"
    }
    else {
        Write-Host '登录自启项不存在，或未指向当前安装目录，未做修改。'
    }
    Write-Host "程序文件和日志保留在：$installRoot"
    Write-Host "日志路径：$logPath"
}

$exitCode = 0
try {
    if ($Status -and $Uninstall) {
        throw '不能同时使用 -Status 和 -Uninstall。'
    }
    if ($Status) {
        Show-GuardStatus
    }
    elseif ($Uninstall) {
        Invoke-UninstallGuard
    }
    else {
        Invoke-InstallGuard
    }
}
catch {
    Write-Host ''
    Write-Host ('操作失败：' + $_.Exception.Message) -ForegroundColor Red
    $exitCode = 1
}

if (-not $NoPause) {
    Write-Host ''
    Read-Host '按 Enter 键退出' | Out-Null
}
exit $exitCode
