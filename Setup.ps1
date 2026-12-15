param([switch]$DryRun)

$ErrorActionPreference = 'Stop'
$SrcDir     = $PSScriptRoot
$InstallDir = Join-Path $env:ProgramData 'TouchpadNoEdgeDrag'
$ExeDest    = Join-Path $InstallDir 'TouchpadNoEdgeDrag.exe'
$TaskName   = 'TouchpadNoEdgeDrag'

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if ($DryRun) {
    $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $cs  = Join-Path $SrcDir 'TouchpadNoEdgeDrag.cs'
    if (-not (Test-Path $cs))  { throw "Missing source: $cs" }
    if (-not (Test-Path $csc)) { throw "Missing compiler: $csc" }
    $tmpExe = Join-Path $env:TEMP 'TouchpadNoEdgeDrag_dryrun.exe'
    & $csc /nologo /target:winexe /optimize+ "/out:$tmpExe" $cs
    if ($LASTEXITCODE -ne 0) { throw "Compile failed: $LASTEXITCODE" }
    $p = Start-Process -FilePath $tmpExe -ArgumentList '--self-test' -Wait -PassThru -NoNewWindow
    Remove-Item $tmpExe -Force -ErrorAction SilentlyContinue
    if ($p.ExitCode -ne 0) { throw "Self-test failed: $($p.ExitCode)" }
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    $null = New-ScheduledTaskAction -Execute $ExeDest
    $null = New-ScheduledTaskTrigger -AtLogOn -User $me
    $null = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Seconds 0) -MultipleInstances IgnoreNew
    $null = New-ScheduledTaskPrincipal -UserId $me -LogonType Interactive -RunLevel Highest
    Write-Host '[DRY-RUN OK] 编译、自检与计划任务参数全部通过。' -ForegroundColor Green
    exit 0
}

# Auto-elevate via UAC if not Administrator
if (-not (Test-IsAdmin)) {
    Write-Host '正在请求管理员权限...'
    Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`""
    )
    exit 0
}

Write-Host '=================================================='
Write-Host '  TouchpadNoEdgeDrag 一键配置工具'
Write-Host '  彻底关闭 Windows 触摸板按住拖拽边缘续滑'
Write-Host '=================================================='
Write-Host ''
Write-Host '  [1] 安装并设置开机自启（推荐，永久生效）'
Write-Host '  [2] 卸载并移除开机自启'
Write-Host '  [0] 退出'
Write-Host ''
$choice = (Read-Host '请输入选项 (1/2/0)').Trim()

try {
    if ($choice -eq '1') {
        Write-Host ''
        Write-Host '[1/4] 准备程序文件...'
        New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
        Get-Process -Name 'TouchpadNoEdgeDrag' -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Milliseconds 300

        $csSrc  = Join-Path $SrcDir 'TouchpadNoEdgeDrag.cs'
        $exeSrc = Join-Path $SrcDir 'TouchpadNoEdgeDrag.exe'
        $csc    = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

        if ((Test-Path $csSrc) -and (Test-Path $csc)) {
            Write-Host '      检测到源码，正在使用系统内置编译器生成最新程序...'
            & $csc /nologo /target:winexe /optimize+ "/out:$ExeDest" $csSrc
            if ($LASTEXITCODE -ne 0) { throw "编译失败 (exit $LASTEXITCODE)" }
        } elseif (Test-Path $exeSrc) {
            Copy-Item -Path $exeSrc -Destination $ExeDest -Force
        } else {
            throw '当前目录下未找到 TouchpadNoEdgeDrag.cs 或 TouchpadNoEdgeDrag.exe'
        }

        Write-Host '[2/4] 关闭 Windows 11 原生边缘自动滚动（EdgeAutoPanningEnabled=0）...'
        $ptpKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad'
        if (Test-Path $ptpKey) {
            Set-ItemProperty -Path $ptpKey -Name 'EdgeAutoPanningEnabled' -Type DWord -Value 0 -ErrorAction SilentlyContinue
        }

        Write-Host '[3/4] 注册最高权限开机自启计划任务（不限电池、不限运行时间）...'
        Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $TaskName -ErrorAction SilentlyContinue
        $me        = [Security.Principal.WindowsIdentity]::GetCurrent().Name
        $action    = New-ScheduledTaskAction -Execute $ExeDest
        $trigger   = New-ScheduledTaskTrigger -AtLogOn -User $me
        $settings  = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Seconds 0) -MultipleInstances IgnoreNew
        $principal = New-ScheduledTaskPrincipal -UserId $me -LogonType Interactive -RunLevel Highest
        Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null
        Start-ScheduledTask -TaskName $TaskName

        Write-Host '[4/4] 校验运行状态...'
        Start-Sleep -Seconds 1
        $running = Get-Process -Name 'TouchpadNoEdgeDrag' -ErrorAction SilentlyContinue
        Write-Host ''
        if ($running) {
            Write-Host '[完成] 安装并启动成功！' -ForegroundColor Green
            Write-Host "       安装路径: $ExeDest"
            Write-Host '       以后开机自动以最高权限静默运行，你可以删除下载的临时目录了。'
        } else {
            Write-Host '[提示] 计划任务已注册成功，下次登录将自动启动；若现在未看到托盘图标，可重新登录测试。' -ForegroundColor Yellow
        }
    }
    elseif ($choice -eq '2') {
        Write-Host ''
        Write-Host '正在卸载 TouchpadNoEdgeDrag...'
        Get-Process -Name 'TouchpadNoEdgeDrag' -ErrorAction SilentlyContinue | Stop-Process -Force
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
        Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $TaskName -ErrorAction SilentlyContinue
        if (Test-Path $InstallDir) { Remove-Item -Path $InstallDir -Recurse -Force -ErrorAction SilentlyContinue }
        Write-Host ''
        Write-Host '[完成] 已彻底卸载并移除开机自启。' -ForegroundColor Green
    }
    else {
        exit 0
    }
}
catch {
    Write-Host ''
    Write-Host "[错误] $($_.Exception.Message)" -ForegroundColor Red
}

Write-Host ''
Read-Host '按回车键关闭窗口'