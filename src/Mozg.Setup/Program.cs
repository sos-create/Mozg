using System.Diagnostics;
using System.Windows.Forms;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Mozg.Setup;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                InstallerEngine.RunSelfTestAsync(args).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex)
            {
                try
                {
                    var installRoot = args.Length >= 4 ? Path.GetFullPath(args[3]) : AppContext.BaseDirectory;
                    var parent = Path.GetDirectoryName(installRoot) ?? Path.GetTempPath();
                    Directory.CreateDirectory(parent);
                    File.WriteAllText(Path.Combine(parent, ".Mozg.Setup.selftest.log"), ex.ToString());
                }
                catch { }
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new SetupForm());
        return 0;
    }
}

internal sealed record InstallProgress(
    int StageIndex,
    string Status,
    long BytesRead = 0,
    long? TotalBytes = null);

internal sealed class ModelAsset(string name, long size, string sha256)
{
    public string Name { get; } = name;
    public long Size { get; } = size;
    public string Sha256 { get; } = sha256;
    public string Url => InstallerEngine.PayloadBaseUrl + Uri.EscapeDataString(Name);
}

internal sealed class InstallerEngine
{
    private const string PayloadTag = "mozg-payload-v0.1.0";
    private const long CoreSpaceReserve = 512L * 1024 * 1024;
    private const long MaximumCoreArchiveBytes = 500L * 1024 * 1024;

    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly ModelAsset[] ModelAssets =
    [
        new("Qwen3VL-2B-Instruct-Q4_K_M.gguf", 1_107_409_952L,
            "089d75c52f4b7ffc56ba998ffc50aae89fcafc755f9e7208aacca281dca6c2ae"),
        new("mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf", 445_053_216L,
            "f9a68fabba69c3b81e153367b2c7521030b0fa8bb0de400c9599c8e6725f9c82"),
        new("ggml-base.bin", 147_951_465L,
            "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe")
    ];

    public static string PayloadBaseUrl =>
        $"https://github.com/sos-create/Mozg/releases/download/{PayloadTag}/";

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.None
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Mozg-Setup", "0.2.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        return client;
    }

    public static long EstimateRequiredSpace(string installRoot)
    {
        var modelsDirectory = Path.Combine(installRoot, "Data", "Models");
        long required = CoreSpaceReserve;
        foreach (var model in ModelAssets)
        {
            var path = Path.Combine(modelsDirectory, model.Name);
            if (!File.Exists(path) || new FileInfo(path).Length != model.Size)
                required = checked(required + model.Size);
        }
        return required;
    }

    public async Task InstallAsync(
        string installRoot,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(installRoot);
        Directory.CreateDirectory(root);
        StopProcessesUnderRoot(root);

        var stagingDirectory = Path.Combine(root, ".mozsetup");
        Directory.CreateDirectory(stagingDirectory);
        var coreArchive = Path.Combine(stagingDirectory, "Mozg-core-win-x64.zip");

        try
        {
            progress?.Report(new InstallProgress(0, "Загружаю файлы программы..."));
            await DownloadCoreAsync(coreArchive, progress, cancellationToken).ConfigureAwait(false);

            progress?.Report(new InstallProgress(0, "Распаковываю программу и встроенные движки..."));
            ExtractCoreArchive(coreArchive, root);
            File.Delete(coreArchive);

            var modelsDirectory = Path.Combine(root, "Data", "Models");
            Directory.CreateDirectory(modelsDirectory);

            for (var index = 0; index < ModelAssets.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await EnsureRemoteModelAsync(
                    ModelAssets[index],
                    modelsDirectory,
                    index + 1,
                    progress,
                    cancellationToken).ConfigureAwait(false);
            }

            FinalizeInstallation(root);
            progress?.Report(new InstallProgress(3, "Установка завершена.", 1, 1));
        }
        finally
        {
            TryDeleteDirectory(stagingDirectory);
        }
    }

    private static async Task DownloadCoreAsync(
        string destination,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var partPath = destination + ".part";
        TryDeleteFile(partPath);
        var url = PayloadBaseUrl + "Mozg-core-win-x64.zip";
        try
        {
            using var response = await Http.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var length = response.Content.Headers.ContentLength;
            if (length.HasValue && (length.Value <= 0 || length.Value > MaximumCoreArchiveBytes))
                throw new InvalidDataException($"Некорректный размер архива ядра: {length.Value} байт.");

            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var output = new FileStream(
                partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

            var buffer = new byte[1024 * 1024];
            long totalRead = 0;
            while (true)
            {
                var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                totalRead += read;
                if (totalRead > MaximumCoreArchiveBytes)
                    throw new InvalidDataException("Архив ядра превышает допустимый размер 500 МБ.");
                progress?.Report(new InstallProgress(0, "Загружаю файлы программы...", totalRead, length));
            }

            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (length.HasValue && totalRead != length.Value)
                throw new IOException("Загрузка архива ядра завершилась неполностью.");

            File.Move(partPath, destination, overwrite: true);
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    private static void ExtractCoreArchive(string archivePath, string destinationRoot)
    {
        var root = Path.GetFullPath(destinationRoot);
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        using (var archive = ZipFile.OpenRead(archivePath))
        {
            foreach (var entry in archive.Entries)
            {
                var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(target, root, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Архив содержит путь за пределами папки установки.");
                }
            }
        }

        ZipFile.ExtractToDirectory(archivePath, root, overwriteFiles: true);

        string[] requiredFiles =
        [
            "Mozg.exe",
            Path.Combine("LlamaRuntime", "llama-server.exe"),
            Path.Combine("SpeechRuntime", "whisper-cli.exe"),
            Path.Combine("CameraRuntime", "MozgCamera.dll"),
            "Uninstall-Mozg.ps1",
            Path.Combine("Licenses", "README.md")
        ];
        foreach (var relativePath in requiredFiles)
        {
            var fullPath = Path.Combine(root, relativePath);
            if (!File.Exists(fullPath))
                throw new InvalidDataException($"В пакете программы отсутствует обязательный файл: {relativePath}");
        }
    }

    private static async Task EnsureRemoteModelAsync(
        ModelAsset model,
        string modelsDirectory,
        int stageIndex,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var destination = Path.Combine(modelsDirectory, model.Name);
        if (await IsValidModelAsync(destination, model, cancellationToken).ConfigureAwait(false))
        {
            progress?.Report(new InstallProgress(stageIndex, $"{model.Name}: уже установлена и проверена.", model.Size, model.Size));
            return;
        }

        // An invalid old file is not useful. Delete it before downloading so an
        // upgrade does not need twice the model size as temporary free space.
        TryDeleteFile(destination);
        var partPath = destination + ".part";
        TryDeleteFile(partPath);

        try
        {
            await DownloadFileAsync(model.Url, partPath, model, stageIndex, progress, cancellationToken)
                .ConfigureAwait(false);

            var actualHash = await ComputeSha256Async(partPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualHash, model.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"SHA-256 не совпадает для {model.Name}. Файл удалён.");

            var actualSize = new FileInfo(partPath).Length;
            if (actualSize != model.Size)
                throw new InvalidDataException($"Размер {model.Name} не совпадает с ожидаемым.");

            File.Move(partPath, destination, overwrite: true);
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    private static async Task DownloadFileAsync(
        string url,
        string destination,
        ModelAsset model,
        int stageIndex,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value != model.Size)
            throw new InvalidDataException($"Сервер сообщил неверный размер файла {model.Name}.");

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

        var buffer = new byte[1024 * 1024];
        long totalRead = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            totalRead += read;
            progress?.Report(new InstallProgress(stageIndex, $"Загружаю {model.Name}...", totalRead, contentLength ?? model.Size));
        }

        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (totalRead != model.Size)
            throw new IOException($"Загружен неполный файл {model.Name}: {totalRead} из {model.Size} байт.");
    }

    private static async Task EnsureLocalModelAsync(
        ModelAsset model,
        string sourceDirectory,
        string modelsDirectory,
        int stageIndex,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var source = Path.Combine(sourceDirectory, model.Name);
        var destination = Path.Combine(modelsDirectory, model.Name);
        if (!File.Exists(source))
            throw new FileNotFoundException($"Не найден тестовый файл модели: {source}");

        var sourceHash = await ComputeSha256Async(source, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(sourceHash, model.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Тестовый файл {model.Name} не прошёл SHA-256.");

        if (await IsValidModelAsync(destination, model, cancellationToken).ConfigureAwait(false))
        {
            progress?.Report(new InstallProgress(stageIndex, $"{model.Name}: уже установлена и проверена.", model.Size, model.Size));
            return;
        }

        TryDeleteFile(destination);
        var partPath = destination + ".part";
        TryDeleteFile(partPath);
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await input.CopyToAsync(output, 1024 * 1024, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            var copiedHash = await ComputeSha256Async(partPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(copiedHash, model.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Копия {model.Name} не прошла SHA-256.");

            File.Move(partPath, destination, overwrite: true);
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    private static async Task<bool> IsValidModelAsync(
        string path,
        ModelAsset model,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return false;
        var info = new FileInfo(path);
        if (info.Length != model.Size) return false;

        var hash = await ComputeSha256Async(path, cancellationToken).ConfigureAwait(false);
        return string.Equals(hash, model.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void FinalizeInstallation(string root)
    {
        var dataDirectory = Path.Combine(root, "Data");
        var modelsDirectory = Path.Combine(dataDirectory, "Models");
        var adaptersDirectory = Path.Combine(dataDirectory, "Adapters");
        Directory.CreateDirectory(modelsDirectory);
        Directory.CreateDirectory(adaptersDirectory);

        File.WriteAllText(Path.Combine(root, ".mozg-portable"), string.Empty);

        var startScript = string.Join("\r\n", new[]
        {
            "@echo off",
            "set \"MOZG_HOME=%~dp0Data\"",
            "set \"DOTNET_BUNDLE_EXTRACT_BASE_DIR=%~dp0Data\\RuntimeCache\"",
            "set \"TEMP=%~dp0Data\\Temp\"",
            "set \"TMP=%~dp0Data\\Temp\"",
            "if not exist \"%~dp0Data\\RuntimeCache\" mkdir \"%~dp0Data\\RuntimeCache\"",
            "if not exist \"%~dp0Data\\Temp\" mkdir \"%~dp0Data\\Temp\"",
            "start \"\" \"%~dp0Mozg.exe\"",
            string.Empty
        });
        File.WriteAllText(Path.Combine(root, "Start-Mozg.cmd"), startScript, Encoding.ASCII);

        var removeScript = string.Join("\r\n", new[]
        {
            "@echo off",
            "cd /d \"%TEMP%\"",
            "powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"%~dp0Uninstall-Mozg.ps1\"",
            string.Empty
        });
        File.WriteAllText(Path.Combine(root, "Remove-Mozg.cmd"), removeScript, Encoding.ASCII);

        string[] obsoleteFiles =
        [
            "Qwen3-VL-2B-Instruct-Q8_0.gguf",
            "Qwen3-VL-2B-Instruct-Q8_0.gguf.part",
            "mmproj-Qwen3-VL-2B-Instruct-Q8_0.gguf",
            "mmproj-Qwen3-VL-2B-Instruct-Q8_0.gguf.part"
        ];
        foreach (var name in obsoleteFiles)
            TryDeleteFile(Path.Combine(modelsDirectory, name));
    }

    private static void StopProcessesUnderRoot(string root)
    {
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == Environment.ProcessId) continue;
                var executable = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(executable) ||
                    !executable.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            catch
            {
                // A process from another user/session may not expose MainModule.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static async Task RunSelfTestAsync(string[] args)
    {
        if (args.Length != 4)
            throw new ArgumentException("Usage: Mozg-Setup.exe --self-test <core.zip> <models-directory> <install-root>");

        var coreArchive = Path.GetFullPath(args[1]);
        var modelsDirectory = Path.GetFullPath(args[2]);
        var installRoot = Path.GetFullPath(args[3]);

        Directory.CreateDirectory(installRoot);
        StopProcessesUnderRoot(installRoot);
        ExtractCoreArchive(coreArchive, installRoot);

        var targetModels = Path.Combine(installRoot, "Data", "Models");
        Directory.CreateDirectory(targetModels);
        for (var index = 0; index < ModelAssets.Length; index++)
        {
            await EnsureLocalModelAsync(
                ModelAssets[index], modelsDirectory, targetModels, index + 1, null, CancellationToken.None)
                .ConfigureAwait(false);
        }

        FinalizeInstallation(installRoot);
    }
}
