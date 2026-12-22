param([ValidateSet("win-x64", "win-arm64")][string]$Runtime = "win-x64")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src/Mozg.App/Mozg.App.csproj"
$output = Join-Path $root "artifacts/publish"
$coreStage = Join-Path $root "artifacts/core-stage"
$coreZip = Join-Path $root "artifacts/Mozg-core-$Runtime.zip"
$releaseModels = Join-Path $root "artifacts/release-models"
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
if (Test-Path $coreStage) { Remove-Item $coreStage -Recurse -Force }
if (Test-Path $coreZip) { Remove-Item $coreZip -Force }
if (Test-Path $releaseModels) { Remove-Item $releaseModels -Recurse -Force }
New-Item -ItemType Directory -Path $output -Force | Out-Null
New-Item -ItemType Directory -Path (Split-Path $coreZip) -Force | Out-Null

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

# The installer downloads model files directly into Data/Models. They are kept in
# this CI publish folder for integration tests, but excluded from the small core ZIP.
$modelSource = Join-Path $root "artifacts/native/Models"
$modelAssets = @(
    @{
        Name = "Qwen3VL-2B-Instruct-Q4_K_M.gguf"
        Sha256 = "089d75c52f4b7ffc56ba998ffc50aae89fcafc755f9e7208aacca281dca6c2ae"
    },
    @{
        Name = "mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf"
        Sha256 = "f9a68fabba69c3b81e153367b2c7521030b0fa8bb0de400c9599c8e6725f9c82"
    },
    @{
        Name = "ggml-base.bin"
        Sha256 = "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe"
    }
)
$missingModels = @($modelAssets | Where-Object { -not (Test-Path (Join-Path $modelSource $_.Name)) })
if ($missingModels.Count -gt 0) {
    $stageScript = Join-Path $PSScriptRoot "stage-models.ps1"
    if (-not (Test-Path $stageScript)) { throw "Model staging script is missing: $stageScript" }
    & $stageScript
}

$modelOutput = Join-Path $output "Data/Models"
New-Item -ItemType Directory -Path $modelOutput -Force | Out-Null
foreach ($asset in $modelAssets) {
    $sourcePath = Join-Path $modelSource $asset.Name
    if (-not (Test-Path $sourcePath)) {
        throw "Offline model bundle is missing $sourcePath. Stage the verified model files before publishing."
    }
    $actualHash = (Get-FileHash -Path $sourcePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $asset.Sha256) {
        throw "Offline model SHA-256 mismatch for $($asset.Name): expected $($asset.Sha256), received $actualHash"
    }
    Copy-Item $sourcePath (Join-Path $modelOutput $asset.Name) -Force
}

$adapterOutput = Join-Path $output "Data/Adapters"
New-Item -ItemType Directory -Path $adapterOutput -Force | Out-Null
$adapterInstructions = Join-Path $root "assets/Adapters/README.txt"
if (-not (Test-Path $adapterInstructions)) {
    throw "Adapter instructions were not found: $adapterInstructions"
}
Copy-Item $adapterInstructions (Join-Path $adapterOutput "README.txt") -Force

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

# Prepare an application-only ZIP. Do not copy the multi-GB Data/Models folder
# into staging: robocopy excludes it at source and keeps all user-facing paths.
New-Item -ItemType Directory -Path $coreStage -Force | Out-Null
$robocopyArgs = @(
    $output, $coreStage, "/E",
    "/XD", (Join-Path $output "Data/Models"),
    "/NFL", "/NDL", "/NJH", "/NJS", "/NC", "/NS"
)
& robocopy @robocopyArgs
if ($LASTEXITCODE -ge 8) { throw "Failed to stage the core installer payload (robocopy exit code $LASTEXITCODE)." }
$global:LASTEXITCODE = 0

# The old PowerShell installer expected the models to be bundled beside it.
# The user-facing path is now Mozg-Setup.exe, so do not ship this obsolete entry point.
$legacyInstallScript = Join-Path $coreStage "Install-Mozg.ps1"
if (Test-Path $legacyInstallScript) { Remove-Item $legacyInstallScript -Force }

Compress-Archive -Path (Join-Path $coreStage "*") -DestinationPath $coreZip -CompressionLevel Optimal -Force
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($coreZip)
try {
    $coreNames = @($archive.Entries | ForEach-Object { $_.FullName })
    if ($coreNames -match "(?i)^Data/Models/") {
        throw "Core archive unexpectedly contains model files; models must be downloaded separately by Mozg-Setup.exe."
    }
    foreach ($required in @(
        "Mozg.exe", "LlamaRuntime/llama-server.exe", "SpeechRuntime/whisper-cli.exe",
        "CameraRuntime/MozgCamera.dll", "Uninstall-Mozg.ps1", "Licenses/README.md",
        "Data/Adapters/README.txt"
    )) {
        if ($coreNames -notcontains $required) { throw "Core ZIP is missing required file: $required" }
    }
}
finally { $archive.Dispose() }

New-Item -ItemType Directory -Path $releaseModels -Force | Out-Null
foreach ($asset in $modelAssets) {
    Copy-Item (Join-Path $modelSource $asset.Name) (Join-Path $releaseModels $asset.Name) -Force
}

$installedBytes = [long](Get-ChildItem $output -File -Recurse | Measure-Object -Property Length -Sum).Sum
$modelsInstalledBytes = [long](Get-ChildItem $modelOutput -File -Recurse | Measure-Object -Property Length -Sum).Sum
$coreZipBytes = (Get-Item $coreZip).Length
if ($installedBytes -gt 5000000000) {
    throw "Установленный комплект превышает лимит 5 GB: $installedBytes bytes."
}
if ($coreZipBytes -gt 500000000) {
    throw "Core payload ZIP is larger than the installer staging limit of 500 MB: $coreZipBytes bytes."
}

Write-Host "Папка публикации для CI: $output"
Write-Host "Размер установленного комплекта: $installedBytes bytes"
Write-Host "Размер встроенных моделей: $modelsInstalledBytes bytes"
Write-Host "Core ZIP for bootstrap installer: $coreZip"
Write-Host "Core ZIP size: $coreZipBytes bytes"
Write-Host "Separate model release assets: $releaseModels"
Get-ChildItem $output -File -Recurse | Select-Object FullName, Length
Get-Item $coreZip | Select-Object Name, Length
Get-ChildItem $releaseModels -File | Select-Object Name, Length
