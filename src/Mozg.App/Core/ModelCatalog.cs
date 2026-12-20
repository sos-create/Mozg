namespace Mozg.Core;

public sealed record ModelAsset(string FileName, Uri DownloadUri, long ExpectedSizeBytes, string Purpose, string ExpectedSha256);

public static class ModelCatalog
{
    // Maintainer-published ggml-org Qwen3-VL-2B-Instruct Q8_0 GGUF revision.
    // The main language model and vision projector are separate, immutable files.
    public const string ModelId = "Qwen3-VL-2B-Instruct-Q8_0";
    private const string GgmlOrgRevision = "ea6a11058182570be6436b9a2e4ee7f7b49f908d";

    public static readonly ModelAsset LanguageModel = new(
        "Qwen3-VL-2B-Instruct-Q8_0.gguf",
        new Uri("https://huggingface.co/ggml-org/Qwen3-VL-2B-Instruct-GGUF/resolve/" + GgmlOrgRevision + "/Qwen3-VL-2B-Instruct-Q8_0.gguf?download=true"),
        1_830_000_000,
        "Языковая модель Q8_0 (ggml-org)",
        "b7802e29f71a9e5b5e3f83f613df898a2204342dcea71a231ea501d481813c39");

    public static readonly ModelAsset VisionProjector = new(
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

    public static long TotalDownloadBytes =>
        LanguageModel.ExpectedSizeBytes + VisionProjector.ExpectedSizeBytes + WhisperBase.ExpectedSizeBytes;
}
