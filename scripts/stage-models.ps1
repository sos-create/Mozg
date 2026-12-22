param()
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $root "artifacts/native/Models"
New-Item -ItemType Directory -Path $target -Force | Out-Null

$assets = @(
    @{
        Name = "Qwen3VL-2B-Instruct-Q4_K_M.gguf"
        Uri = "https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/d38d39f5972e27cd58023f9b1e9f994b0c85ca47/Qwen3VL-2B-Instruct-Q4_K_M.gguf?download=true"
        Sha256 = "089d75c52f4b7ffc56ba998ffc50aae89fcafc755f9e7208aacca281dca6c2ae"
    },
    @{
        Name = "mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf"
        Uri = "https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/d38d39f5972e27cd58023f9b1e9f994b0c85ca47/mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf?download=true"
        Sha256 = "f9a68fabba69c3b81e153367b2c7521030b0fa8bb0de400c9599c8e6725f9c82"
    },
    @{
        Name = "ggml-base.bin"
        Uri = "https://huggingface.co/ggerganov/whisper.cpp/resolve/0b364b566045a405be7225ee1e415a073e04da77/ggml-base.bin?download=true"
        Sha256 = "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe"
    }
)

foreach ($asset in $assets) {
    $destination = Join-Path $target $asset.Name
    $partial = $destination + ".part"

    if (Test-Path $destination) {
        $currentHash = (Get-FileHash -Path $destination -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($currentHash -eq $asset.Sha256) {
            Write-Host "Already verified: $($asset.Name)"
            continue
        }
        Remove-Item $destination -Force
    }

    if (Test-Path $partial) { Remove-Item $partial -Force }
    Write-Host "Downloading offline model asset: $($asset.Name)"
    Invoke-WebRequest -Uri $asset.Uri -OutFile $partial -Headers @{
        "User-Agent" = "Mozg-Offline-Installer/1.0"
    }

    $actualHash = (Get-FileHash -Path $partial -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $asset.Sha256) {
        Remove-Item $partial -Force -ErrorAction SilentlyContinue
        throw "SHA-256 mismatch for $($asset.Name): expected $($asset.Sha256), received $actualHash"
    }

    Move-Item -Path $partial -Destination $destination -Force
    Write-Host "Verified and staged: $($asset.Name) ($((Get-Item $destination).Length) bytes)"
}
