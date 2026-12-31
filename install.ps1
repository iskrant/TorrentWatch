<#
    Установка TorrentWatch: копирует dist\TorrentWatch.exe в Program Files и регистрирует
    задачу планировщика «TorrentWatch» с запуском при входе в систему и правами администратора
    (без них недоступен ETW-режим).

    Запускать из обычного PowerShell: .\install.ps1
    Если прав администратора нет, скрипт сам перезапустит себя через UAC (запрос «Разрешить
    внесение изменений?») и после завершения оставит окно открытым до нажатия Enter.
    Флаг -NoPause отключает паузу в конце (для автоматизации).
#>
[CmdletBinding()]
param(
    [string]$SourceDir = (Join-Path $PSScriptRoot 'dist'),
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'TorrentWatch'),
    [switch]$NoStart,
    [switch]$NoPause,
    # Внутренний флаг: скрипт уже перезапущен через UAC.
    [switch]$ElevatedFromUac
)

$ErrorActionPreference = 'Stop'

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-IsAdmin)) {
    $parts = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ('"' + $PSCommandPath + '"'))
    foreach ($k in $PSBoundParameters.Keys) {
        if ($k -eq 'ElevatedFromUac') { continue }
        $v = $PSBoundParameters[$k]
        if ($v -is [switch]) {
            if ($v.IsPresent) { $parts += "-$k" }
        }
        else {
            $parts += "-$k"
            $parts += '"' + ([string]$v).Replace('"', '\"') + '"'
        }
    }
    $parts += '-ElevatedFromUac'

    Write-Host 'TorrentWatch: требуются права администратора — запрашиваю UAC…'
    $psExe = (Get-Process -Id $PID).Path
    try {
        $proc = Start-Process -FilePath $psExe -ArgumentList ($parts -join ' ') `
            -Verb RunAs -WorkingDirectory (Get-Location).Path -PassThru
    }
    catch {
        Write-Host ('UAC отклонён или запуск с повышением не удался: ' + $_.Exception.Message) -ForegroundColor Red
        exit 1
    }

    $proc.WaitForExit()
    exit $proc.ExitCode
}

$exitCode = 0
try {
    $user = "$env:USERDOMAIN\$env:USERNAME"
    $sourceExe = Join-Path $SourceDir 'TorrentWatch.exe'
    if (-not (Test-Path $sourceExe)) {
        throw "Не найден $sourceExe. Сначала выполните .\build.ps1 (нужен .NET SDK 10)."
    }

    Get-Process TorrentWatch -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 700

    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    Copy-Item (Join-Path $SourceDir '*') $InstallDir -Recurse -Force
    $exe = Join-Path $InstallDir 'TorrentWatch.exe'

    # Ярлык в меню Пуск (общая группа программ «TorrentWatch»).
    $startMenu = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\TorrentWatch'
    New-Item -ItemType Directory -Force -Path $startMenu | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    $lnk = $shell.CreateShortcut((Join-Path $startMenu 'TorrentWatch.lnk'))
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $InstallDir
    $lnk.IconLocation = "$exe,0"
    $lnk.Description = 'TorrentWatch — уведомления о торрент-трафике'
    $lnk.Save()
    Write-Host "Ярлык добавлен в меню Пуск: $startMenu"

    $action = New-ScheduledTaskAction -Execute $exe
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
    $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -StartWhenAvailable -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew

    Register-ScheduledTask -TaskName 'TorrentWatch' -Action $action -Trigger $trigger -Principal $principal `
        -Settings $settings -Description 'TorrentWatch: уведомления о торрент-трафике (ETW)' -Force | Out-Null

    Write-Host "Установлено: $exe"
    Write-Host 'Ярлык добавлен в меню Пуск: TorrentWatch.'
    Write-Host "Задача 'TorrentWatch' зарегистрирована (вход $user, наивысшие права)."

    if (-not $NoStart) {
        Start-ScheduledTask -TaskName 'TorrentWatch'
        Write-Host 'Задача запущена — значок TorrentWatch должен появиться в трее.'
    }
}
catch {
    Write-Host ('ОШИБКА: ' + $_.Exception.Message) -ForegroundColor Red
    $exitCode = 1
}
finally {
    if ($ElevatedFromUac -and -not $NoPause) {
        try { Read-Host 'Нажмите Enter, чтобы закрыть окно' | Out-Null } catch { }
    }
}

exit $exitCode
