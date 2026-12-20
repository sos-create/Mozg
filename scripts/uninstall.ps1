$ErrorActionPreference = "Stop"
$installRoot = [IO.Path]::GetFullPath($PSScriptRoot)

Get-Process -Name "Mozg" -ErrorAction SilentlyContinue | Stop-Process -Force
try {
    $prefix = $installRoot.TrimEnd('\') + '\'
    Get-CimInstance Win32_Process -ErrorAction Stop | Where-Object {
        $_.ExecutablePath -and $_.ExecutablePath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)
    } | ForEach-Object {
        Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue
    }
} catch {
    Write-Warning "Не удалось проверить все дочерние процессы: $($_.Exception.Message)"
}

Start-Sleep -Milliseconds 700
if (Test-Path $installRoot) {
    Remove-Item $installRoot -Recurse -Force
    Write-Host "Удалена папка Mozg и все её данные на внешнем накопителе: $installRoot"
}
