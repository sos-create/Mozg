param([string]$Source = $PSScriptRoot, [switch]$NoAutoStart)
$ErrorActionPreference = "Stop"
$installRoot = Join-Path $env:LOCALAPPDATA "Programs/Mozg"
$exe = Join-Path $installRoot "Mozg.exe"
$startMenu = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs"
$shortcutPath = Join-Path $startMenu "Mozg.lnk"
$uninstallShortcutPath = Join-Path $startMenu "Удалить Mozg.lnk"

if (-not (Test-Path (Join-Path $Source "Mozg.exe"))) {
    throw "Не найден Mozg.exe в '$Source'. Укажи папку публикации или распакуй ZIP и запусти Install-Mozg.ps1."
}
if (Test-Path $installRoot) { Remove-Item $installRoot -Recurse -Force }
New-Item -ItemType Directory -Path $installRoot -Force | Out-Null
Copy-Item (Join-Path $Source "*") $installRoot -Recurse -Force

$ws = New-Object -ComObject WScript.Shell
$shortcut = $ws.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $installRoot
$shortcut.Description = "Mozg — локальное управление компьютером"
$shortcut.Save()

$uninstallScript = Join-Path $installRoot "Uninstall-Mozg.ps1"
if (Test-Path $uninstallScript) {
    $removeLink = $ws.CreateShortcut($uninstallShortcutPath)
    $removeLink.TargetPath = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $removeLink.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$uninstallScript`""
    $removeLink.WorkingDirectory = $env:TEMP
    $removeLink.Description = "Полное удаление Mozg и его локальных данных"
    $removeLink.Save()
}

$startup = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs/Startup"
$startupShortcut = Join-Path $startup "Mozg.lnk"
if (-not $NoAutoStart) {
    New-Item -ItemType Directory -Path $startup -Force | Out-Null
    $auto = $ws.CreateShortcut($startupShortcut)
    $auto.TargetPath = $exe
    $auto.WorkingDirectory = $installRoot
    $auto.Save()
}
elseif (Test-Path $startupShortcut) {
    Remove-Item $startupShortcut -Force
}

Write-Host "Mozg установлен: $exe"
Write-Host "Данные, память, снимки экрана и модели находятся в %LOCALAPPDATA%/Mozg."
Write-Host "Для удаления выбери «Удалить Mozg» в меню «Пуск» или запусти Uninstall-Mozg.ps1."
