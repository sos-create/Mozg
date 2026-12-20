$ErrorActionPreference = "Stop"
$installRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$startMenu = Join-Path $env:APPDATA "Microsoft/Windows/Start Menu/Programs"
$startupShortcut = Join-Path $startMenu "Startup/Mozg.lnk"
$shortcuts = @(
    (Join-Path $startMenu "Mozg.lnk"),
    (Join-Path $startMenu "Mozg Remove.lnk"),
    $startupShortcut
)

Get-Process -Name "Mozg" -ErrorAction SilentlyContinue | Stop-Process -Force
try {
    $prefix = $installRoot.TrimEnd('\') + '\'
    Get-CimInstance Win32_Process -ErrorAction Stop | Where-Object {
        $_.ExecutablePath -and $_.ExecutablePath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)
    } | ForEach-Object {
        Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
    }
} catch { Write-Warning "Не удалось проверить все дочерние процессы: $($_.Exception.Message)" }

Start-Sleep -Milliseconds 700
foreach ($path in $shortcuts) {
    if (Test-Path $path) { Remove-Item $path -Force }
}
if (Test-Path $installRoot) {
    Remove-Item $installRoot -Recurse -Force
    Write-Host "Удалена папка Mozg и данные на внешнем накопителе: $installRoot"
}
