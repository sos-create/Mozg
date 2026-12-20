namespace Mozg.Core;

public sealed record ModelAsset(string FileName, Uri DownloadUri, long ExpectedSizeBytes, string Purpose, string ExpectedSha256);

public static class ModelCatalog
{
    // Qwen3-VL-2B is Apache-2.0 and uses a split GGUF layout:
    // 1.11 GB Q4_K_M language model + 445 MB Q8_0 visual projector.
    public const string ModelId = "Qwen3-VL-2B-Instruct";
    public static readonly ModelAsset LanguageModel = new(
        "Qwen3VL-2B-Instruct-Q4_K_M.gguf",
        new Uri("https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/d38d39f5972e27cd58023f9b1e9f994b0c85ca47/Qwen3VL-2B-Instruct-Q4_K_M.gguf?download=true"),
        1_110_000_000,
        "Языковая модель (Q4_K_M)",
        "089d75c52f4b7ffc56ba998ffc50aae89fcafc755f9e7208aacca281dca6c2ae");

    public static readonly ModelAsset VisionProjector = new(
        "mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf",
        new Uri("https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/d38d39f5972e27cd58023f9b1e9f994b0c85ca47/mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf?download=true"),
        445_000_000,
        "Модуль зрения (Q8_0)",
        "f9a68fabba69c3b81e153367b2c7521030b0fa8bb0de400c9599c8e6725f9c82");

    public static readonly ModelAsset WhisperBase = new(
        "ggml-base.bin",
        new Uri("https://huggingface.co/ggerganov/whisper.cpp/resolve/0b364b566045a405be7225ee1e415a073e04da77/ggml-base.bin?download=true"),
        148_897_792,
        "Модель распознавания русской речи (Whisper base)",
        "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe");

    public static long TotalDownloadBytes =>
        LanguageModel.ExpectedSizeBytes + VisionProjector.ExpectedSizeBytes + WhisperBase.ExpectedSizeBytes;
}
