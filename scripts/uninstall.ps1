$ErrorActionPreference = "Stop"
$installRoot = Join-Path $env:LOCALAPPDATA "Programs/Mozg"
$dataRoot = Join-Path $env:LOCALAPPDATA "Mozg"
$startMenuShortcut = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs/Mozg.lnk"
$uninstallShortcut = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs/Удалить Mozg.lnk"
$startupShortcut = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs/Startup/Mozg.lnk"

Get-Process -Name "Mozg" -ErrorAction SilentlyContinue | Stop-Process -Force
foreach ($path in @($startMenuShortcut, $uninstallShortcut, $startupShortcut, $installRoot, $dataRoot)) {
    if (Test-Path $path) {
        Remove-Item $path -Recurse -Force
        Write-Host "Удалено: $path"
    }
}
Write-Host "Mozg удалён: приложение, память, снимки экрана, кэш и все загруженные им модели."
