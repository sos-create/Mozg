using Mozg.Platform;
namespace Mozg.Core;

public sealed record ModelAsset(string FileName, Uri DownloadUri, long ExpectedSizeBytes, string Purpose, string ExpectedSha256);

public static class ModelCatalog
{
    private const string QwenOfficialRevision = "d38d39f5972e27cd58023f9b1e9f994b0c85ca47";
    private const string GgmlOrgRevision = "ea6a11058182570be6436b9a2e4ee7f7b49f908d";

    // Q4_K_M for low-power CPUs; Q8_0 for systems with more CPU/RAM or discrete VRAM.
    public static readonly ModelAsset LanguageModelQ4 = new(
        "Qwen3VL-2B-Instruct-Q4_K_M.gguf",
        new Uri("https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/" + QwenOfficialRevision + "/Qwen3VL-2B-Instruct-Q4_K_M.gguf?download=true"),
        1_110_000_000,
        "Языковая модель Q4_K_M для маломощного CPU (официальный Qwen)",
        "089d75c52f4b7ffc56ba998ffc50aae89fcafc755f9e7208aacca281dca6c2ae");

    public static readonly ModelAsset VisionProjectorQ4 = new(
        "mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf",
        new Uri("https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/" + QwenOfficialRevision + "/mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf?download=true"),
        445_000_000,
        "Модуль зрения Q8_0 для Q4-модели (официальный Qwen)",
        "f9a68fabba69c3b81e153367b2c7521030b0fa8bb0de400c9599c8e6725f9c82");

    public static readonly ModelAsset LanguageModelQ8 = new(
        "Qwen3-VL-2B-Instruct-Q8_0.gguf",
        new Uri("https://huggingface.co/ggml-org/Qwen3-VL-2B-Instruct-GGUF/resolve/" + GgmlOrgRevision + "/Qwen3-VL-2B-Instruct-Q8_0.gguf?download=true"),
        1_830_000_000,
        "Языковая модель Q8_0 (ggml-org)",
        "b7802e29f71a9e5b5e3f83f613df898a2204342dcea71a231ea501d481813c39");

    public static readonly ModelAsset VisionProjectorQ8 = new(
        "mmproj-Qwen3-VL-2B-Instruct-Q8_0.gguf",
        new Uri("https://huggingface.co/ggml-org/Qwen3-VL-2B-Instruct-GGUF/resolve/" + GgmlOrgRevision + "/mmproj-Qwen3-VL-2B-Instruct-Q8_0.gguf?download=true"),
        445_000_000,
        "Модуль зрения Q8_0 (ggml-org)",
        "69066c8f279ec85ff48ab4059f6ebba0d2932ca57667f2bbdac7d9805bca9e7b");

    public static readonly ModelAsset WhisperBase = new(
        "ggml-base.bin",
        new Uri("https://huggingface.co/ggerganov/whisper.cpp/resolve/0b364b566045a405be7225ee1e415a073e04da77/ggml-base.bin?download=true"),
        148_897_792,
        "Модель распознавания русской речи (Whisper base)",
        "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe");

    public static ModelAsset GetLanguageModel(HardwareProfile hardware) =>
        hardware.Tuning.UseQ4Model ? LanguageModelQ4 : LanguageModelQ8;

    public static ModelAsset GetVisionProjector(HardwareProfile hardware) =>
        hardware.Tuning.UseQ4Model ? VisionProjectorQ4 : VisionProjectorQ8;

    public static long GetTotalDownloadBytes(HardwareProfile hardware) =>
        GetLanguageModel(hardware).ExpectedSizeBytes +
        GetVisionProjector(hardware).ExpectedSizeBytes +
        WhisperBase.ExpectedSizeBytes;
}
