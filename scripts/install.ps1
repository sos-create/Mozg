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
    $candidates = @()
    # Do not mistake a second internal disk for removable storage. Auto-selection
    # accepts only disks Windows identifies as USB; explicit DestinationRoot remains
    # available for managed environments and CI test volumes.
    foreach ($disk in (Get-Disk -ErrorAction Stop | Where-Object {
        $_.BusType -eq 'USB' -and -not $_.IsSystem -and -not $_.IsBoot
    })) {
        foreach ($partition in (Get-Partition -DiskNumber $disk.Number -ErrorAction SilentlyContinue | Where-Object DriveLetter)) {
            $volume = Get-Volume -DriveLetter $partition.DriveLetter -ErrorAction SilentlyContinue
            if ($volume -and $volume.SizeRemaining -gt 3GB) {
                $candidates += [pscustomobject]@{
                    DeviceID = "$($partition.DriveLetter):"
                    FreeSpace = [long]$volume.SizeRemaining
                    Size = [long]$volume.Size
                    VolumeName = $volume.FileSystemLabel
                }
            }
        }
    }

    $candidates = @($candidates | Sort-Object DeviceID)
    if ($candidates.Count -eq 0) {
        throw "Не найден USB-накопитель с более чем 3 ГБ свободного места. Подключи внешний USB-диск или укажи его путь через -DestinationRoot."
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
$requestedRoot = [IO.Path]::GetPathRoot($installRoot)
if ($installRoot.TrimEnd('\') -eq $requestedRoot.TrimEnd('\')) {
    # When a drive root is supplied explicitly, place all installed files in one folder.
    $installRoot = Join-Path $installRoot "Mozg"
}
$systemRoot = [IO.Path]::GetPathRoot($env:SystemDrive)
if ($installRoot.StartsWith($systemRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Установка на системный диск запрещена. Укажи внешний накопитель."
}
if (Test-Path $installRoot) {
    if (-not (Test-Path (Join-Path $installRoot "Mozg.exe"))) {
        throw "Папка назначения уже существует и не похожа на установку Mozg: $installRoot"
    }
    Get-Process -Name Mozg -ErrorAction SilentlyContinue | Stop-Process -Force

    # Keep persistent user data (memory, settings, tasks and imported adapters).
    # Replace the program/runtime files only; copy the bundled Data contents over them.
    Get-ChildItem -LiteralPath $installRoot -Force |
        Where-Object { $_.Name -ne "Data" } |
        Remove-Item -Recurse -Force
}
New-Item -ItemType Directory -Path $installRoot -Force | Out-Null
Copy-Item (Join-Path $Source "*") $installRoot -Recurse -Force

# Remove only the two obsolete Q8 model files from earlier Mozg builds.
# User memory, settings, pending tasks and their own adapter files remain untouched.
$modelDirectory = Join-Path $installRoot "Data/Models"
$obsoleteModels = @(
    "Qwen3-VL-2B-Instruct-Q8_0.gguf",
    "Qwen3-VL-2B-Instruct-Q8_0.gguf.part",
    "mmproj-Qwen3-VL-2B-Instruct-Q8_0.gguf",
    "mmproj-Qwen3-VL-2B-Instruct-Q8_0.gguf.part"
)
foreach ($obsoleteName in $obsoleteModels) {
    $obsoletePath = Join-Path $modelDirectory $obsoleteName
    if (Test-Path $obsoletePath) {
        Remove-Item -LiteralPath $obsoletePath -Force
        Write-Host "Removed obsolete model file: $obsoleteName"
    }
}

New-Item -ItemType File -Path (Join-Path $installRoot ".mozg-portable") -Force | Out-Null

$startLauncher = Join-Path $installRoot "Start-Mozg.cmd"
@'
@echo off
set "MOZG_HOME=%~dp0Data"
set "DOTNET_BUNDLE_EXTRACT_BASE_DIR=%~dp0Data\RuntimeCache"
set "TEMP=%~dp0Data\Temp"
set "TMP=%~dp0Data\Temp"
if not exist "%~dp0Data\RuntimeCache" mkdir "%~dp0Data\RuntimeCache"
if not exist "%~dp0Data\Temp" mkdir "%~dp0Data\Temp"
start "" "%~dp0Mozg.exe"
'@ | Set-Content -Path $startLauncher -Encoding ASCII

$removeLauncher = Join-Path $installRoot "Remove-Mozg.cmd"
@'
@echo off
cd /d "%TEMP%"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Uninstall-Mozg.ps1"
'@ | Set-Content -Path $removeLauncher -Encoding ASCII

Write-Host "Mozg установлен на внешний накопитель: $installRoot"
Write-Host "Все файлы приложения, модели, память, журналы и снимки экрана находятся на этом накопителе."
Write-Host "Программа и все изменяемые данные размещены внутри одной папки: $installRoot"
Write-Host "Запуск вручную: $startLauncher"
Write-Host "Удаление: $removeLauncher"
Write-Host "Установщик не запускает Mozg и не создаёт автозапуск Windows. Приложение включается только кнопкой в его окне."
