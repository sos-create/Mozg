using System.IO;
using System.Diagnostics;
using System.ComponentModel;
using Mozg.Platform;

namespace Mozg.Core;

public sealed class WhisperCliService
{
    private readonly ModelDownloadService _models;

    public WhisperCliService(ModelDownloadService models) => _models = models;

    public string RuntimePath => Path.Combine(AppContext.BaseDirectory, "SpeechRuntime", "whisper-cli.exe");

    public async Task<string> TranscribeRussianAsync(string wavPath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(RuntimePath))
            throw new FileNotFoundException("В сборке Mozg не найден встроенный модуль распознавания речи.", RuntimePath);
        if (!File.Exists(_models.WhisperModelPath))
            throw new InvalidOperationException("Сначала загрузи локальную модель распознавания речи вместе с мозгом.");
        if (!File.Exists(wavPath))
            throw new FileNotFoundException("Не найден файл записи микрофона.", wavPath);

        var outputPrefix = Path.Combine(AppPaths.Logs, $"speech-{Guid.NewGuid():N}");
        var outputTextPath = outputPrefix + ".txt";
        var startInfo = new ProcessStartInfo
        {
            FileName = RuntimePath,
            WorkingDirectory = Path.GetDirectoryName(RuntimePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        startInfo.ArgumentList.Add("-m");
        startInfo.ArgumentList.Add(_models.WhisperModelPath);
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add(wavPath);
        startInfo.ArgumentList.Add("-l");
        startInfo.ArgumentList.Add("ru");
        startInfo.ArgumentList.Add("-t");
        startInfo.ArgumentList.Add("2");
        startInfo.ArgumentList.Add("-otxt");
        startInfo.ArgumentList.Add("-of");
        startInfo.ArgumentList.Add(outputPrefix);
        startInfo.ArgumentList.Add("-np");
        startInfo.ArgumentList.Add("-nt");
        startInfo.ArgumentList.Add("-sns");
        startInfo.ArgumentList.Add("-nf");

        try
        {
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
                throw new InvalidOperationException("Не удалось запустить локальное распознавание речи.");

            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }

                try { await process.WaitForExitAsync().ConfigureAwait(false); }
                catch (InvalidOperationException) { }
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                throw;
            }

            await stdoutTask.ConfigureAwait(false);
            var errorText = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Whisper завершился с кодом {process.ExitCode}: {Trim(errorText, 1200)}");
            if (!File.Exists(outputTextPath))
                throw new IOException("Whisper завершился без текстового результата.");

            var text = (await File.ReadAllTextAsync(outputTextPath, cancellationToken).ConfigureAwait(false)).Trim();
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException("Не удалось распознать речь. Попробуй говорить ближе к микрофону.");
            return text;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        finally
        {
            TryDelete(outputTextPath);
            TryDelete(wavPath);
        }
    }

    private static string Trim(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
