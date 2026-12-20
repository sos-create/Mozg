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

Compress-Archive -Path (Join-Path $output "*") -DestinationPath $zip -Force
Write-Host "Папка публикации: $output"
Write-Host "Архив: $zip"
Get-Item (Join-Path $output "Mozg.exe"), $zip | Select-Object Name, Length
