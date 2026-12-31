# Сборка TorrentWatch в один self-contained exe (dist\TorrentWatch.exe).
# Требуется .NET SDK 10. Если dotnet не в PATH, укажите путь: .\build.ps1 -Dotnet "C:\path\to\dotnet.exe"
param(
    [string]$Dotnet = 'dotnet',
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot 'src\TorrentWatch.csproj'
$out = Join-Path $PSScriptRoot 'dist'

& $Dotnet publish $proj -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=false `
    -p:DebugType=none `
    -o $out
if ($LASTEXITCODE -ne 0) { throw "publish завершился с ошибкой $LASTEXITCODE" }

$exe = Join-Path $out 'TorrentWatch.exe'
$mb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "Готово: $exe ($mb МБ)"
