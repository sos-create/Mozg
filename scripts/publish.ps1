param([ValidateSet("win-x64", "win-arm64")][string]$Runtime = "win-x64")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src/Mozg.App/Mozg.App.csproj"
$output = Join-Path $root "artifacts/publish"
$zip = Join-Path $root "artifacts/Mozg-$Runtime.zip"
$nativeRuntime = Join-Path $root "artifacts/native/LlamaRuntime"
$speechRuntime = Join-Path $root "artifacts/native/SpeechRuntime"
$cameraRuntime = Join-Path $root "artifacts/native/CameraRuntime"

if (-not (Test-Path (Join-Path $nativeRuntime "llama-server.exe"))) {
    throw "Built-in llama-server.exe was not staged. Build the native runtime before publishing Mozg."
}
if (-not (Test-Path (Join-Path $speechRuntime "whisper-cli.exe"))) {
    throw "Built-in whisper-cli.exe was not staged. Build the speech runtime before publishing Mozg."
}
if (-not (Test-Path (Join-Path $cameraRuntime "MozgCamera.dll"))) {
    throw "Built-in MozgCamera.dll was not staged. Build the camera runtime before publishing Mozg."
}

if (Test-Path $output) { Remove-Item $output -Recurse -Force }
New-Item -ItemType Directory -Path $output -Force | Out-Null
New-Item -ItemType Directory -Path (Split-Path $zip) -Force | Out-Null

dotnet publish $project -c Release -r $Runtime --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish завершился с кодом $LASTEXITCODE" }

$runtimeOutput = Join-Path $output "LlamaRuntime"
New-Item -ItemType Directory -Path $runtimeOutput -Force | Out-Null
Copy-Item (Join-Path $nativeRuntime "*") $runtimeOutput -Recurse -Force
$speechOutput = Join-Path $output "SpeechRuntime"
New-Item -ItemType Directory -Path $speechOutput -Force | Out-Null
Copy-Item (Join-Path $speechRuntime "*") $speechOutput -Recurse -Force
$cameraOutput = Join-Path $output "CameraRuntime"
New-Item -ItemType Directory -Path $cameraOutput -Force | Out-Null
Get-ChildItem $cameraRuntime -File | Where-Object { $_.Name -ne "MozgCameraSmokeTest.exe" } |
    Copy-Item -Destination $cameraOutput -Force

Copy-Item (Join-Path $PSScriptRoot "install.ps1") (Join-Path $output "Install-Mozg.ps1") -Force
Copy-Item (Join-Path $PSScriptRoot "uninstall.ps1") (Join-Path $output "Uninstall-Mozg.ps1") -Force

$licenseSource = Join-Path $root "licenses"
if (Test-Path $licenseSource) {
    $licenseOutput = Join-Path $output "Licenses"
    New-Item -ItemType Directory -Path $licenseOutput -Force | Out-Null
    Copy-Item (Join-Path $licenseSource "*") $licenseOutput -Recurse -Force
}

$pdb = Join-Path $output "Mozg.pdb"
if (Test-Path $pdb) { Remove-Item $pdb -Force }

Compress-Archive -Path (Join-Path $output "*") -DestinationPath $zip -Force
$installedBytes = (Get-ChildItem $output -File -Recurse | Measure-Object -Property Length -Sum).Sum
Write-Host "Папка публикации: $output"
Write-Host "Размер установленного комплекта: $installedBytes bytes"
Write-Host "Архив: $zip"
Get-ChildItem $output -File -Recurse | Select-Object FullName, Length
Get-Item $zip | Select-Object Name, Length
