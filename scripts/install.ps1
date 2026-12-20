param(
    [string]$Source = $PSScriptRoot,
    [string]$DestinationRoot,
    [switch]$NoAutoStart
)
$ErrorActionPreference = "Stop"

if (-not (Test-Path (Join-Path $Source "Mozg.exe"))) {
    throw "Не найден Mozg.exe в '$Source'. Распакуй ZIP и запусти Install-Mozg.ps1."
}

if ([string]::IsNullOrWhiteSpace($DestinationRoot)) {
    $systemDrive = $env:SystemDrive.TrimEnd(':')
    $candidates = @(Get-CimInstance Win32_LogicalDisk | Where-Object {
        $_.DeviceID.TrimEnd(':') -ne $systemDrive -and
        $_.DriveType -in 2, 3 -and
        $_.Size -gt 0 -and
        $_.FreeSpace -gt 3GB
    } | Sort-Object DeviceID)

    if ($candidates.Count -eq 0) {
        throw "Не найден внешний накопитель с более чем 3 ГБ свободного места. Подключи внешний диск и повтори установку."
    }

    Write-Host "Выбери внешний накопитель (системный диск исключён):"
    for ($i = 0; $i -lt $candidates.Count; $i++) {
        $drive = $candidates[$i]
        $free = [math]::Round($drive.FreeSpace / 1GB, 1)
        Write-Host "[$($i + 1)] $($drive.DeviceID)  свободно $free ГБ  $($drive.VolumeName)"
    }
    $choice = 0
    while ($choice -lt 1 -or $choice -gt $candidates.Count) {
        $raw = Read-Host "Номер накопителя"
        if (-not [int]::TryParse($raw, [ref]$choice)) { $choice = 0 }
    }
    $DestinationRoot = Join-Path "$($candidates[$choice - 1].DeviceID)\" "Mozg"
}

$installRoot = [IO.Path]::GetFullPath($DestinationRoot)
$systemRoot = [IO.Path]::GetPathRoot($env:SystemDrive)
if ($installRoot.StartsWith($systemRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Установка на системный диск запрещена. Укажи внешний накопитель."
}
if (Test-Path $installRoot) {
    $existingExe = Join-Path $installRoot "Mozg.exe"
    if (-not (Test-Path $existingExe)) {
        throw "Папка назначения уже существует и не похожа на установку Mozg: $installRoot"
    }
    Get-Process -Name Mozg -ErrorAction SilentlyContinue | Stop-Process -Force
    Remove-Item $installRoot -Recurse -Force
}
New-Item -ItemType Directory -Path $installRoot -Force | Out-Null
Copy-Item (Join-Path $Source "*") $installRoot -Recurse -Force
New-Item -ItemType File -Path (Join-Path $installRoot ".mozg-portable") -Force | Out-Null

$exe = Join-Path $installRoot "Mozg.exe"
$startMenu = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs"
New-Item -ItemType Directory -Path $startMenu -Force | Out-Null
$ws = New-Object -ComObject WScript.Shell
$shortcut = $ws.CreateShortcut((Join-Path $startMenu "Mozg.lnk"))
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $installRoot
$shortcut.Description = "Mozg — локальный ИИ на внешнем накопителе"
$shortcut.Save()

$uninstallScript = Join-Path $installRoot "Uninstall-Mozg.ps1"
if (Test-Path $uninstallScript) {
    $remove = $ws.CreateShortcut((Join-Path $startMenu "Mozg Remove.lnk"))
    $remove.TargetPath = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $remove.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$uninstallScript`""
    $remove.WorkingDirectory = $env:TEMP
    $remove.Save()
}
$startup = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs/Startup"
$startupShortcut = Join-Path $startup "Mozg.lnk"
if (-not $NoAutoStart) {
    New-Item -ItemType Directory -Path $startup -Force | Out-Null
    $auto = $ws.CreateShortcut($startupShortcut)
    $auto.TargetPath = $exe
    $auto.WorkingDirectory = $installRoot
    $auto.Save()
} elseif (Test-Path $startupShortcut) {
    Remove-Item $startupShortcut -Force
}

Write-Host "Mozg установлен на внешний накопитель: $installRoot"
Write-Host "Модели, память, журналы и снимки экрана будут храниться в $installRoot\Data."
Write-Host "Если накопитель отключён, Mozg не сможет запуститься или получить доступ к данным."
