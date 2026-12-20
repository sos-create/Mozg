using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json;
using Mozg.Core;

using System.Net.Http;
namespace Mozg.Platform;

public sealed class LlamaRuntimeService : IAsyncDisposable
{
    private readonly ModelDownloadService _models;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private Process? _process;
    private int _port;
    private readonly HttpClient _healthClient = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly HttpClient _inferenceProbeClient = new() { Timeout = TimeSpan.FromSeconds(180) };

    public LlamaRuntimeService(ModelDownloadService models) => _models = models;

    public Uri ApiBaseUri => new($"http://127.0.0.1:{_port}/");
    public bool IsProcessRunning => _process is { HasExited: false };
    public bool UsingCpuFallback { get; private set; }
    public string RuntimePath => Path.Combine(AppContext.BaseDirectory, "LlamaRuntime", "llama-server.exe");

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsProcessRunning && await IsHealthyAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await ValidateInferenceAsync(cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    WriteRuntimeLog($"Existing model server passed health check but failed inference validation: {ex.Message}");
                    StopProcess();
                }
            }

            if (!_models.AreModelsInstalled)
                throw new InvalidOperationException("Сначала скачай локальные модели Mozg.");
            if (!File.Exists(RuntimePath))
                throw new FileNotFoundException("В сборке Mozg не найден встроенный llama-server.exe.", RuntimePath);

            StopProcess();
            _port = ReserveLoopbackPort();

            // Do not probe a Vulkan backend on CPU-only or battery-powered profiles.
            // This avoids false GPU status and prevents loading a backend the profile rejected.
            if (!_models.Hardware.Tuning.TryVulkan)
            {
                UsingCpuFallback = true;
                try
                {
                    await StartServerAsync(useGpuAuto: false, cancellationToken).ConfigureAwait(false);
                    await ValidateInferenceAsync(cancellationToken).ConfigureAwait(false);
                    WriteRuntimeLog($"Local model server passed inference validation in CPU mode using profile '{_models.Hardware.Tuning.ProfileName}'.");
                    return;
                }
                catch (OperationCanceledException)
                {
                    StopProcess();
                    throw;
                }
                catch (Exception cpuError)
                {
                    StopProcess();
                    throw new InvalidOperationException(
                        "Не удалось запустить локальную модель в CPU-режиме, выбранном профилем оборудования. Проверь Logs/llama-runtime.log.",
                        cpuError);
                }
            }

            UsingCpuFallback = false;
            try
            {
                await StartServerAsync(useGpuAuto: true, cancellationToken).ConfigureAwait(false);
                await ValidateInferenceAsync(cancellationToken).ConfigureAwait(false);
                WriteRuntimeLog("Local model server passed inference validation with Vulkan and up to 99 GPU layers.");
            }
            catch (OperationCanceledException)
            {
                StopProcess();
                throw;
            }
            catch (Exception gpuError) when (gpuError is not OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                StopProcess();

                WriteRuntimeLog($"GPU/Vulkan startup or inference failed; retrying with CPU-only mode. Reason: {gpuError.GetType().Name}: {gpuError.Message}");
                try
                {
                    await StartServerAsync(useGpuAuto: false, cancellationToken).ConfigureAwait(false);
                    await ValidateInferenceAsync(cancellationToken).ConfigureAwait(false);
                    UsingCpuFallback = true;
                    WriteRuntimeLog("Local model server passed inference validation in CPU fallback mode.");
                }
                catch (Exception cpuError)
                {
                    StopProcess();
                    if (cpuError is OperationCanceledException) throw;
                    throw new AggregateException(
                        "Не удалось запустить и проверить локальную модель ни через GPU/Vulkan, ни в CPU-режиме. Проверь Logs/llama-runtime.log и драйвер видеокарты.",
                        gpuError,
                        cpuError);
                }
            }
        }
        finally
        {
            _startGate.Release();
        }
    }

    private async Task StartServerAsync(bool useGpuAuto, CancellationToken cancellationToken)
    {
        StopProcess();

        // llama.cpp auto-discovers dynamic backend DLLs next to the executable.
        // A CPU fallback must not load ggml-vulkan.dll on a machine without a usable GPU:
        // isolate the CPU runtime in its own directory and omit Vulkan backend DLLs.
        var executablePath = useGpuAuto ? RuntimePath : PrepareCpuRuntime();

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        startInfo.ArgumentList.Add("--model");
        startInfo.ArgumentList.Add(_models.LanguageModelPath);
        startInfo.ArgumentList.Add("--mmproj");
        startInfo.ArgumentList.Add(_models.VisionProjectorPath);
        startInfo.ArgumentList.Add("--host");
        startInfo.ArgumentList.Add("127.0.0.1");
        startInfo.ArgumentList.Add("--port");
        startInfo.ArgumentList.Add(_port.ToString());
        startInfo.ArgumentList.Add("--alias");
        startInfo.ArgumentList.Add("mozg-local");
        startInfo.ArgumentList.Add("--ctx-size");
        startInfo.ArgumentList.Add(_models.Hardware.Tuning.ContextSize.ToString());
        // Windows stack-overflow crashes have been reproduced in mmap loading
        // for the maintained Qwen3-VL GGUF. The 2B Q8 model fits in ordinary RAM,
        // so use read-based loading to keep both Vulkan and CPU fallback stable.
        startInfo.ArgumentList.Add("--load-mode");
        startInfo.ArgumentList.Add("none");
        startInfo.ArgumentList.Add("--batch-size");
        startInfo.ArgumentList.Add(_models.Hardware.Tuning.BatchSize.ToString());
        startInfo.ArgumentList.Add("--ubatch-size");
        startInfo.ArgumentList.Add(_models.Hardware.Tuning.MicroBatchSize.ToString());
        startInfo.ArgumentList.Add("--image-max-tokens");
        startInfo.ArgumentList.Add(_models.Hardware.Tuning.ImageMaxTokens.ToString());
        startInfo.ArgumentList.Add("--threads");
        startInfo.ArgumentList.Add(_models.Hardware.Tuning.Threads.ToString());
        startInfo.ArgumentList.Add("--n-gpu-layers");
        startInfo.ArgumentList.Add(useGpuAuto ? "99" : "0");
        // Vision projector stays on CPU to reduce VRAM pressure and avoid driver-specific
        // multimodal offload faults. Language layers still use Vulkan when the device exists.
        startInfo.ArgumentList.Add("--no-mmproj-offload");
        if (useGpuAuto)
        {
            // Require a real Vulkan device. Without this, llama.cpp may silently ignore
            // --n-gpu-layers and make the UI incorrectly claim that the GPU is active.
            startInfo.ArgumentList.Add("--device");
            startInfo.ArgumentList.Add("Vulkan0");
        }
        startInfo.ArgumentList.Add("--jinja");
        startInfo.ArgumentList.Add("--no-webui");

        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        _process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) WriteRuntimeLog(e.Data);
        };
        _process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) WriteRuntimeLog(e.Data);
        };

        if (!_process.Start())
            throw new InvalidOperationException("Windows не запустила локальный AI-движок.");

        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        var deadline = DateTime.UtcNow.AddMinutes(5);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_process.HasExited)
                throw new InvalidOperationException(
                    $"Локальный AI-движок завершился с кодом {_process.ExitCode}. Проверь Logs/llama-runtime.log.");

            if (await IsHealthyAsync(cancellationToken).ConfigureAwait(false))
                return;

            await Task.Delay(750, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException("Локальная модель не успела загрузиться за 5 минут.");
    }

    private string PrepareCpuRuntime()
    {
        var sourceDirectory = Path.GetDirectoryName(RuntimePath)!;
        var cpuDirectory = AppPaths.EnsureDirectory("CpuRuntime");

        foreach (var existingFile in Directory.EnumerateFiles(cpuDirectory, "*", SearchOption.AllDirectories))
            File.Delete(existingFile);
        foreach (var existingDirectory in Directory.EnumerateDirectories(cpuDirectory, "*", SearchOption.AllDirectories)
                     .OrderByDescending(path => path.Length))
            Directory.Delete(existingDirectory, recursive: false);

        foreach (var sourceFile in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var fileName = Path.GetFileName(sourceFile);
            if (Path.GetExtension(sourceFile).Equals(".dll", StringComparison.OrdinalIgnoreCase) &&
                fileName.Contains("vulkan", StringComparison.OrdinalIgnoreCase))
                continue;

            var relativePath = Path.GetRelativePath(sourceDirectory, sourceFile);
            var destination = Path.Combine(cpuDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(sourceFile, destination, overwrite: true);
        }

        var cpuExecutable = Path.Combine(cpuDirectory, "llama-server.exe");
        if (!File.Exists(cpuExecutable))
            throw new FileNotFoundException(
                "Не удалось подготовить изолированный CPU runtime llama.cpp.",
                cpuExecutable);

        if (Directory.EnumerateFiles(cpuDirectory, "*vulkan*.dll", SearchOption.AllDirectories).Any())
            throw new InvalidOperationException("CPU runtime содержит Vulkan backend DLL; изоляция CPU-режима не удалась.");

        WriteRuntimeLog($"Prepared CPU-only runtime in {cpuDirectory}; Vulkan backend DLLs were excluded.");
        return cpuExecutable;
    }

    private async Task ValidateInferenceAsync(CancellationToken cancellationToken)
    {
        var request = new
        {
            model = "mozg-local",
            temperature = 0,
            max_tokens = 12,
            stream = false,
            messages = new[]
            {
                new { role = "user", content = "Reply with one short Russian word confirming that you are ready." }
            }
        };

        using var response = await _inferenceProbeClient.PostAsJsonAsync(
            new Uri(ApiBaseUri, "v1/chat/completions"),
            request,
            cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Локальная модель не прошла тестовую генерацию (HTTP {(int)response.StatusCode}): {Trim(body, 1000)}");

        using var document = JsonDocument.Parse(body);
        var text = document.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("Локальная модель вернула пустой результат в тестовой генерации.");

        WriteRuntimeLog($"Inference validation passed. Model response: {Trim(text, 120)}");
    }

    private static string Trim(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..maximumLength] + "…";

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        if (_port <= 0) return false;
        try
        {
            using var response = await _healthClient.GetAsync(
                new Uri(ApiBaseUri, "health"), cancellationToken).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK;
        }
        catch (HttpRequestException) { return false; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
    }

    public async ValueTask DisposeAsync()
    {
        await _startGate.WaitAsync().ConfigureAwait(false);
        try { StopProcess(); }
        finally
        {
            _startGate.Release();
            _startGate.Dispose();
            _healthClient.Dispose();
            _inferenceProbeClient.Dispose();
        }
    }

    private void StopProcess()
    {
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally
        {
            try
            {
                if (_process is not null && !_process.HasExited)
                    _process.WaitForExit(5000);
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            _process?.Dispose();
            _process = null;
        }
    }

    private static int ReserveLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void WriteRuntimeLog(string line)
    {
        try
        {
            var path = Path.Combine(AppPaths.Logs, "llama-runtime.log");
            if (File.Exists(path) && new FileInfo(path).Length > 2 * 1024 * 1024)
            {
                var lines = File.ReadAllLines(path);
                File.WriteAllLines(path, lines.TakeLast(2000));
            }
            File.AppendAllText(path, $"[{DateTimeOffset.Now:O}] {line}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
