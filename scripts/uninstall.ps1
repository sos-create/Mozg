$ErrorActionPreference = "Stop"
$installRoot = Join-Path $env:LOCALAPPDATA "Programs/Mozg"
$dataRoot = Join-Path $env:LOCALAPPDATA "Mozg"
$startMenuShortcut = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs/Mozg.lnk"
$uninstallShortcut = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs/Удалить Mozg.lnk"
$startupShortcut = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs/Startup/Mozg.lnk"

# Stop Mozg itself first.
Get-Process -Name "Mozg" -ErrorAction SilentlyContinue | Stop-Process -Force

# Also stop only bundled child runtimes whose executable path is inside the Mozg install folder.
try {
    $rootPrefix = [IO.Path]::GetFullPath($installRoot).TrimEnd('\') + '\'
    $bundledProcesses = Get-CimInstance -ClassName Win32_Process -ErrorAction Stop |
        Where-Object {
            $_.ExecutablePath -and
            $_.ExecutablePath.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)
        }

    foreach ($process in $bundledProcesses) {
        try {
            Stop-Process -Id $process.ProcessId -Force -ErrorAction Stop
            Write-Host "Остановлен процесс Mozg: $($process.Name) (PID $($process.ProcessId))"
        }
        catch {
            Write-Warning "Не удалось остановить PID $($process.ProcessId): $($_.Exception.Message)"
        }
    }
}
catch {
    Write-Warning "Не удалось проверить дочерние процессы Mozg через WMI/CIM: $($_.Exception.Message)"
}

Start-Sleep -Milliseconds 500

foreach ($path in @($startMenuShortcut, $uninstallShortcut, $startupShortcut, $installRoot, $dataRoot)) {
    if (Test-Path $path) {
        Remove-Item $path -Recurse -Force
        Write-Host "Удалено: $path"
    }
}
Write-Host "Mozg удалён: приложение, память, снимки экрана, кэш и все загруженные им модели."
