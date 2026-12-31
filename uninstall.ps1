<#
    Удаление TorrentWatch: останавливает задачу и процесс, удаляет файлы, регистрацию
    протокола torrentwatch:// в HKCU. С -RemoveConfig удаляет и настройки/логи в %LOCALAPPDATA%.

    Запускать из обычного PowerShell: .\uninstall.ps1
    Если прав администратора нет, скрипт сам перезапустит себя через UAC и оставит окно
    открытым до нажатия Enter (-NoPause отключает паузу).
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'TorrentWatch'),
    [switch]$RemoveConfig,
    [switch]$NoPause,
    # Внутренний флаг: скрипт уже перезапущен через UAC.
    [switch]$ElevatedFromUac
)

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
    Stop-ScheduledTask -TaskName 'TorrentWatch' -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName 'TorrentWatch' -Confirm:$false -ErrorAction SilentlyContinue
    Get-Process TorrentWatch -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 700

    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    Remove-Item 'HKCU:\Software\Classes\torrentwatch' -Recurse -Force -ErrorAction SilentlyContinue

    # Ярлыки в меню Пуск
    $startMenu = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\TorrentWatch'
    if (Test-Path $startMenu) { Remove-Item $startMenu -Recurse -Force -ErrorAction SilentlyContinue }

    if ($RemoveConfig) {
        Remove-Item (Join-Path $env:LOCALAPPDATA 'TorrentWatch') -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host 'Настройки и логи удалены.'
    }

    Write-Host 'TorrentWatch удалён.'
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
