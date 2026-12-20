param([string]$Source = (Join-Path (Split-Path -Parent $PSScriptRoot) "artifacts/publish"), [switch]$AutoStart)
$ErrorActionPreference = "Stop"
$installRoot = Join-Path $env:LOCALAPPDATA "Programs/Mozg"
$exe = Join-Path $installRoot "Mozg.exe"
$startMenu = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs"
$shortcutPath = Join-Path $startMenu "Mozg.lnk"

if (-not (Test-Path (Join-Path $Source "Mozg.exe"))) { throw "Не найден Mozg.exe в '$Source'. Сначала запусти scripts/publish.ps1." }
if (Test-Path $installRoot) { Remove-Item $installRoot -Recurse -Force }
New-Item -ItemType Directory -Path $installRoot -Force | Out-Null
Copy-Item (Join-Path $Source "*") $installRoot -Recurse -Force

$ws = New-Object -ComObject WScript.Shell
$shortcut = $ws.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $installRoot
$shortcut.Description = "Mozg — локальное управление компьютером"
$shortcut.Save()

if ($AutoStart) {
    $startup = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs/Startup"
    $auto = $ws.CreateShortcut((Join-Path $startup "Mozg.lnk"))
    $auto.TargetPath = $exe
    $auto.WorkingDirectory = $installRoot
    $auto.Save()
}
Write-Host "Mozg установлен: $exe"
Write-Host "Данные, память, снимки экрана и будущие модели находятся в %LOCALAPPDATA%/Mozg."
Write-Host "Для полного удаления запусти scripts/uninstall.ps1."
