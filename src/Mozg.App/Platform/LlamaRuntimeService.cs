using System.IO;
using System.Diagnostics;
using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json;
using Mozg.Core;

namespace Mozg.Platform;

public sealed class LlamaRuntimeService : IAsyncDisposable
{
    private const int CpuThreads = 2;
    private readonly ModelDownloadService _models;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private Process? _process;
    private int _port;
    private readonly HttpClient _healthClient = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly HttpClient _inferenceProbeClient = new() { Timeout = TimeSpan.FromSeconds(180) };

    public LlamaRuntimeService(ModelDownloadService models) => _models = models;

    public Uri ApiBaseUri => new($"http://127.0.0.1:{_port}/");
    public bool IsProcessRunning => _process is { HasExited: false };
    public event Action<string, bool>? LogMessage;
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

            try
            {
                await StartServerAsync(cancellationToken).ConfigureAwait(false);
                await ValidateInferenceAsync(cancellationToken).ConfigureAwait(false);
                WriteRuntimeLog("Local Q4 model passed inference validation in fixed low-load CPU mode: 2 threads, 4096 context.");
            }
            catch
            {
                StopProcess();
                throw;
            }
        }
        finally
        {
            _startGate.Release();
        }
    }

    private async Task StartServerAsync(CancellationToken cancellationToken)
    {
        StopProcess();

        var startInfo = new ProcessStartInfo
        {
            FileName = RuntimePath,
            WorkingDirectory = Path.GetDirectoryName(RuntimePath)!,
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

        // A single conservative configuration for every computer:
        // CPU only, two threads, modest context and bounded image processing.
        startInfo.ArgumentList.Add("--n-gpu-layers");
        startInfo.ArgumentList.Add("0");
        startInfo.ArgumentList.Add("--threads");
        startInfo.ArgumentList.Add(CpuThreads.ToString());
        startInfo.ArgumentList.Add("--threads-batch");
        startInfo.ArgumentList.Add(CpuThreads.ToString());
        startInfo.ArgumentList.Add("--ctx-size");
        startInfo.ArgumentList.Add("4096");
        startInfo.ArgumentList.Add("--batch-size");
        startInfo.ArgumentList.Add("128");
        startInfo.ArgumentList.Add("--ubatch-size");
        startInfo.ArgumentList.Add("64");
        startInfo.ArgumentList.Add("--image-max-tokens");
        startInfo.ArgumentList.Add("512");
        startInfo.ArgumentList.Add("--load-mode");
        startInfo.ArgumentList.Add("none");
        startInfo.ArgumentList.Add("--jinja");
        startInfo.ArgumentList.Add("--no-webui");

        // Optional fine-tuned LoRA adapters are loaded from the portable data folder.
        // Only GGUF adapters for this exact base model should be placed here.
        var adapterDirectory = AppPaths.EnsureDirectory("Adapters");
        foreach (var adapterPath in Directory.EnumerateFiles(
                     adapterDirectory, "*.gguf", SearchOption.TopDirectoryOnly)
                 .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            startInfo.ArgumentList.Add("--lora");
            startInfo.ArgumentList.Add(adapterPath);
            WriteRuntimeLog($"Loading LoRA adapter: {Path.GetFileName(adapterPath)}");
        }

        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        _process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                WriteRuntimeLog("stderr: " + e.Data);
                LogMessage?.Invoke(e.Data, true);
            }
        };
        _process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                WriteRuntimeLog(e.Data);
                LogMessage?.Invoke(e.Data, false);
            }
        };

        if (!_process.Start())
            throw new InvalidOperationException("Windows не запустила локальный AI-движок.");

        try
        {
            _process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Win32Exception ex)
        {
            WriteRuntimeLog($"Could not lower llama-server process priority; thread limit remains active: {ex.Message}");
        }
        catch (InvalidOperationException ex)
        {
            WriteRuntimeLog($"Could not set llama-server process priority: {ex.Message}");
        }

        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        var deadline = DateTime.UtcNow.AddMinutes(7);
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

        throw new TimeoutException("Локальная модель не успела загрузиться за 7 минут.");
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

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { StopProcess(); }
        finally { _startGate.Release(); }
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
        catch (Win32Exception) { }
        finally
        {
            try
            {
                if (_process is not null && !_process.HasExited)
                    _process.WaitForExit(5000);
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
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
