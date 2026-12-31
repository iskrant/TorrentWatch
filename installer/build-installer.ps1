# Сборка установщика NSIS в dist\TorrentWatch-Setup-<версия>.exe.
# Требуется: собранный dist\TorrentWatch.exe (build.ps1) и makensis.exe.
# makensis ищется в -NsisDir, %NSIS_DIR%, _tools\nsis-3.11, Program Files.
param(
    [string]$NsisDir = '',
    [string]$Version = '1.2.0'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'

if (-not (Test-Path (Join-Path $dist 'TorrentWatch.exe'))) {
    throw "Нет $dist\TorrentWatch.exe — сначала выполните .\build.ps1"
}
if (-not (Test-Path (Join-Path $dist 'amd64\KernelTraceControl.dll'))) {
    throw "Нет $dist\amd64\KernelTraceControl.dll — пересоберите через .\build.ps1"
}

function Find-Makensis {
    param([string]$dir)
    $candidates = @()
    if ($dir) { $candidates += (Join-Path $dir 'makensis.exe') }
    if ($env:NSIS_DIR) { $candidates += (Join-Path $env:NSIS_DIR 'makensis.exe') }
    $candidates += (Join-Path $root '_tools\nsis-3.11\makensis.exe')
    $candidates += 'C:\Program Files (x86)\NSIS\makensis.exe'
    $candidates += 'C:\Program Files\NSIS\makensis.exe'
    $cmd = Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($cmd) { $candidates += $cmd.Source }
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    return $null
}

$makensis = Find-Makensis $NsisDir
if (-not $makensis) {
    throw "makensis.exe не найден. Скачайте NSIS 3.11 (nsis-3.11.zip) и распакуйте в _tools\nsis-3.11 или укажите -NsisDir."
}

$nsi = Join-Path $PSScriptRoot 'TorrentWatch.nsi'
# Версия в .nsi должна совпадать с -Version (правим копию во временном файле, оригинал не трогаем).
$tmpNsi = Join-Path $PSScriptRoot 'TorrentWatch.generated.nsi'
$script = Get-Content $nsi -Raw -Encoding UTF8
$script = $script -replace '(?m)^!define VERSION ".*"$', ('!define VERSION "' + $Version + '"')
$script = $script -replace '(?m)^VIProductVersion ".*"$', ('VIProductVersion "' + $Version + '.0"')
Set-Content -Path $tmpNsi -Value $script -Encoding UTF8BOM

Push-Location $PSScriptRoot
try {
    & $makensis /INPUTCHARSET UTF8 $tmpNsi
    if ($LASTEXITCODE -ne 0) { throw "makensis завершился с ошибкой $LASTEXITCODE" }
}
finally {
    Pop-Location
    Remove-Item $tmpNsi -ErrorAction SilentlyContinue
}

$out = Join-Path $dist ("TorrentWatch-Setup-$Version.exe")
if (-not (Test-Path $out)) { throw "Установщик не найден: $out" }
Write-Host ("Готово: {0} ({1:N1} МБ)" -f $out, ((Get-Item $out).Length / 1MB))
