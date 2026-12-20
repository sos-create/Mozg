namespace Mozg.Core;

public sealed record ModelAsset(string FileName, Uri DownloadUri, long ExpectedSizeBytes, string Purpose);

public static class ModelCatalog
{
    // Qwen3-VL-2B is Apache-2.0 and uses a split GGUF layout:
    // 1.11 GB Q4_K_M language model + 445 MB Q8_0 visual projector.
    public const string ModelId = "Qwen3-VL-2B-Instruct";
    public static readonly ModelAsset LanguageModel = new(
        "Qwen3VL-2B-Instruct-Q4_K_M.gguf",
        new Uri("https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/main/Qwen3VL-2B-Instruct-Q4_K_M.gguf?download=true"),
        1_110_000_000,
        "Языковая модель (Q4_K_M)");

    public static readonly ModelAsset VisionProjector = new(
        "mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf",
        new Uri("https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/main/mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf?download=true"),
        445_000_000,
        "Модуль зрения (Q8_0)");

    public static readonly ModelAsset WhisperBase = new(
        "ggml-base.bin",
        new Uri("https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin?download=true"),
        148_897_792,
        "Модель распознавания русской речи (Whisper base)");

    public static long TotalDownloadBytes =>
        LanguageModel.ExpectedSizeBytes + VisionProjector.ExpectedSizeBytes + WhisperBase.ExpectedSizeBytes;
}
