using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Mozg.Platform;

namespace Mozg.Core;

public sealed record ModelDownloadProgress(string FileName, long DownloadedBytes, long? TotalBytes, string Stage)
{
    public double? Percent => TotalBytes is > 0 ? Math.Clamp(DownloadedBytes * 100.0 / TotalBytes.Value, 0, 100) : null;
}

public sealed class ModelDownloadService
{
    private static readonly HttpClient Http = CreateClient();
    private readonly string _modelDirectory = AppPaths.Models;

    public string LanguageModelPath => Path.Combine(_modelDirectory, ModelCatalog.LanguageModel.FileName);
    public string VisionProjectorPath => Path.Combine(_modelDirectory, ModelCatalog.VisionProjector.FileName);
    public string WhisperModelPath => Path.Combine(_modelDirectory, ModelCatalog.WhisperBase.FileName);
    public double TotalDownloadGb => ModelCatalog.TotalDownloadBytes / 1_000_000_000d;

    public bool AreModelsInstalled =>
        HasExpectedSize(LanguageModelPath, ModelCatalog.LanguageModel.ExpectedSizeBytes) &&
        HasExpectedSize(VisionProjectorPath, ModelCatalog.VisionProjector.ExpectedSizeBytes) &&
        HasExpectedSize(WhisperModelPath, ModelCatalog.WhisperBase.ExpectedSizeBytes);

    public async Task<bool> VerifyInstalledModelsAsync(CancellationToken cancellationToken = default)
    {
        return await IsValidAsync(LanguageModelPath, ModelCatalog.LanguageModel, cancellationToken).ConfigureAwait(false) &&
               await IsValidAsync(VisionProjectorPath, ModelCatalog.VisionProjector, cancellationToken).ConfigureAwait(false) &&
               await IsValidAsync(WhisperModelPath, ModelCatalog.WhisperBase, cancellationToken).ConfigureAwait(false);
    }

    public async Task EnsureModelsAsync(IProgress<ModelDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_modelDirectory);
        await DownloadAssetAsync(ModelCatalog.LanguageModel, progress, cancellationToken).ConfigureAwait(false);
        await DownloadAssetAsync(ModelCatalog.VisionProjector, progress, cancellationToken).ConfigureAwait(false);
        await DownloadAssetAsync(ModelCatalog.WhisperBase, progress, cancellationToken).ConfigureAwait(false);

        // Delete model files left by the former Q8 build after the fixed setup has been downloaded.
        foreach (var obsoleteName in new[]
        {
            "Qwen3-VL-2B-Instruct-Q8_0.gguf",
            "mmproj-Qwen3-VL-2B-Instruct-Q8_0.gguf"
        })
        {
            foreach (var obsoletePath in new[] {
                Path.Combine(_modelDirectory, obsoleteName),
                Path.Combine(_modelDirectory, obsoleteName + ".part")
            })
            {
                try
                {
                    if (File.Exists(obsoletePath))
                        File.Delete(obsoletePath);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private async Task DownloadAssetAsync(ModelAsset asset, IProgress<ModelDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var destination = Path.Combine(_modelDirectory, asset.FileName);
        if (await IsValidAsync(destination, asset, cancellationToken).ConfigureAwait(false))
            return;

        if (File.Exists(destination))
            File.Delete(destination);

        var partial = destination + ".part";
        var existing = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (existing >= asset.ExpectedSizeBytes)
        {
            File.Delete(partial);
            existing = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUri);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        if (existing > 0)
            request.Headers.Range = new RangeHeaderValue(existing, null);

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (existing > 0 && response.StatusCode != HttpStatusCode.PartialContent)
        {
            existing = 0;
            response.Dispose();
            using var freshRequest = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUri);
            freshRequest.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
            using var freshResponse = await Http.SendAsync(freshRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            freshResponse.EnsureSuccessStatusCode();
            await SaveResponseAsync(freshResponse, asset, partial, destination, 0, progress, cancellationToken).ConfigureAwait(false);
            return;
        }

        response.EnsureSuccessStatusCode();
        await SaveResponseAsync(response, asset, partial, destination, existing, progress, cancellationToken).ConfigureAwait(false);
    }

    private static async Task SaveResponseAsync(
        HttpResponseMessage response,
        ModelAsset asset,
        string partial,
        string destination,
        long startingBytes,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var responseLength = response.Content.Headers.ContentLength;
        var total = response.StatusCode == HttpStatusCode.PartialContent
            ? startingBytes + (responseLength ?? 0)
            : responseLength;

        await using var network = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var file = new FileStream(
            partial,
            startingBytes > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var buffer = new byte[1024 * 1024];
        var downloaded = startingBytes;
        var lastReport = Environment.TickCount64;

        while (true)
        {
            var read = await network.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            downloaded += read;

            var now = Environment.TickCount64;
            if (now - lastReport >= 250)
            {
                progress?.Report(new ModelDownloadProgress(asset.FileName, downloaded, total, $"Скачивается: {asset.Purpose}"));
                lastReport = now;
            }
        }

        await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        await file.DisposeAsync().ConfigureAwait(false);
        var actualSize = new FileInfo(partial).Length;
        if (actualSize < asset.ExpectedSizeBytes * 0.98)
            throw new IOException($"Файл {asset.FileName} скачан не полностью: {actualSize:N0} байт из ожидаемых примерно {asset.ExpectedSizeBytes:N0}.");
        if (total.HasValue && actualSize != total.Value)
            throw new IOException($"Размер {asset.FileName} не совпадает с Content-Length: {actualSize:N0} байт вместо {total.Value:N0}.");

        await using (var verifyStream = new FileStream(
            partial, FileMode.Open, FileAccess.Read, FileShare.Read,
            4 * 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, cancellationToken).ConfigureAwait(false));
            if (!hash.Equals(asset.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"SHA-256 не совпал для {asset.FileName}. Ожидался {asset.ExpectedSha256}, получен {hash}. Файл не будет установлен.");
        }

        if (File.Exists(destination)) File.Delete(destination);
        File.Move(partial, destination);
        progress?.Report(new ModelDownloadProgress(asset.FileName, actualSize, actualSize, $"Готово: {asset.Purpose}"));
    }

    private static bool HasExpectedSize(string path, long expectedBytes)
    {
        if (!File.Exists(path)) return false;
        return new FileInfo(path).Length >= expectedBytes * 0.98;
    }

    private static async Task<bool> IsValidAsync(
        string path,
        ModelAsset asset,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return false;

        var info = new FileInfo(path);
        if (info.Length < asset.ExpectedSizeBytes * 0.98)
            return false;

        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4 * 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        return hash.Equals(asset.ExpectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.None
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozg/0.2 (Windows desktop AI)");
        return client;
    }
}
