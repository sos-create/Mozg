param([ValidateSet("win-x64", "win-arm64")][string]$Runtime = "win-x64")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src/Mozg.App/Mozg.App.csproj"
$output = Join-Path $root "artifacts/publish"
$zip = Join-Path $root "artifacts/Mozg-$Runtime.zip"

if (Test-Path $output) { Remove-Item $output -Recurse -Force }
New-Item -ItemType Directory -Path $output -Force | Out-Null
New-Item -ItemType Directory -Path (Split-Path $zip) -Force | Out-Null

dotnet publish $project -c Release -r $Runtime --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish завершился с кодом $LASTEXITCODE" }

# Put the installer and uninstaller beside the executable so the ZIP is self-contained.
Copy-Item (Join-Path $PSScriptRoot "install.ps1") (Join-Path $output "Install-Mozg.ps1") -Force
Copy-Item (Join-Path $PSScriptRoot "uninstall.ps1") (Join-Path $output "Uninstall-Mozg.ps1") -Force

# Symbols are useful for developers but are not needed by users.
$pdb = Join-Path $output "Mozg.pdb"
if (Test-Path $pdb) { Remove-Item $pdb -Force }

Compress-Archive -Path (Join-Path $output "*") -DestinationPath $zip -Force
$installedBytes = (Get-ChildItem $output -File -Recurse | Measure-Object -Property Length -Sum).Sum
Write-Host "Папка публикации: $output"
Write-Host "Размер установленного комплекта: $installedBytes bytes"
Write-Host "Архив: $zip"
Get-ChildItem $output -File | Select-Object Name, Length
Get-Item $zip | Select-Object Name, Length
