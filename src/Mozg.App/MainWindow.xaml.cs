using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading.Channels;
using Mozg.Core;
using Mozg.Platform;

namespace Mozg;

public partial class MainWindow : Window
{
    private readonly ScreenCaptureService _screenCapture = new();
    private readonly WindowService _windows = new();
    private readonly UiAutomationService _uiAutomation = new();
    private readonly AgentMemoryStore _memory = new();
    private readonly SkillStore _skills = new();
    private readonly KnowledgeStore _knowledge = new();
    private readonly PendingTaskStore _pendingTasks = new();
    private readonly AppSettingsStore _settingsStore = new();
    private MozgAppSettings _settings = new();
    private readonly CameraCaptureService _camera = new();
    private readonly AgentCommandProcessor _agent;
    private readonly ModelDownloadService _modelDownloads = new();
    private readonly MicrophoneCaptureService _microphone = new();
    private readonly WhisperCliService _whisper;
    private readonly LocalBrainClient _brainClient;
    private readonly LlamaRuntimeService _runtime;
    private readonly AgentBrainService _brainAgent;
    private CancellationTokenSource? _activeCommand;
    private CancellationTokenSource? _voiceOperation;
    private Task? _voiceTask;
    private CancellationTokenSource? _modelInstallOperation;
    private bool _brainReady;
    private bool _applicationEnabled;
    private bool _closing;
    private readonly DispatcherTimer _screenPreviewTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };

    public MainWindow()
    {
        InitializeComponent();

        _screenPreviewTimer.Tick += (_, _) => UpdateLiveScreenPreview();

        _agent = new AgentCommandProcessor(_screenCapture, _windows, _uiAutomation, _memory);
        _whisper = new WhisperCliService(_modelDownloads);
        _runtime = new LlamaRuntimeService(_modelDownloads);
        _brainClient = new LocalBrainClient(_runtime);
        _runtime.LogMessage += (message, isError) =>
        {
            if (_closing) return;
            Dispatcher.InvokeAsync(() => AppendLog(message, isError));
        };
        var webResearch = new WebResearchService();
        var actionExecutor = new BrainActionExecutor(new DesktopInputService(), _windows, _uiAutomation, _screenCapture, webResearch);
        _brainAgent = new AgentBrainService(_brainClient, _screenCapture, _uiAutomation, actionExecutor,
            _memory, _skills, _camera, _knowledge, _pendingTasks);

        Loaded += async (_, _) =>
        {
            // Opening the window must not start the model, capture the desktop or microphone.
            _settings = await _settingsStore.LoadAsync();
            _settings = _settings with { ContinuousListeningEnabled = false };
            await _settingsStore.SaveAsync(_settings);
            CameraEnabledCheckBox.IsChecked = _settings.CameraEnabled;
            _brainAgent.CameraEnabled = _settings.CameraEnabled;
            await UpdatePendingTaskButtonAsync();

            AppStateText.Text = "ПРИЛОЖЕНИЕ ВЫКЛЮЧЕНО";
            StatusText.Text = "ОЖИДАНИЕ ЗАПУСКА";
            BrainStatusText.Text = _modelDownloads.AreModelsInstalled
                ? "Локальные модели найдены — запуск вручную"
                : "Модели будут загружены при первом включении";
            MicrophoneStatusText.Text = "Не используется";
            StartApplicationButton.IsEnabled = true;
            StopApplicationButton.IsEnabled = false;
            AppendLog("Интерфейс открыт. Mozg ожидает ручного включения.");
        };

        Closed += async (_, _) =>
        {
            _closing = true;
            _applicationEnabled = false;
            _activeCommand?.Cancel();
            _voiceOperation?.Cancel();
            _modelInstallOperation?.Cancel();
            if (_voiceTask is not null)
            {
                try { await _voiceTask; }
                catch (OperationCanceledException) { }
            }
            _screenPreviewTimer.Stop();
            await _screenCapture.StopContinuousCaptureAsync();
            _screenCapture.Dispose();
            await _runtime.DisposeAsync();
        };
    }

    private async void StartApplication_Click(object sender, RoutedEventArgs e) =>
        await StartApplicationAsync();

    private async Task StartApplicationAsync()
    {
        if (_applicationEnabled || _modelInstallOperation is not null)
            return;

        if (_voiceTask is { IsCompleted: false })
        {
            try { await _voiceTask; }
            catch (OperationCanceledException) { }
        }
        _voiceTask = null;

        _modelInstallOperation = new CancellationTokenSource();
        var token = _modelInstallOperation.Token;
        StartApplicationButton.IsEnabled = false;
        StopApplicationButton.IsEnabled = true;
        AppStateText.Text = "ЗАПУСК...";
        StatusText.Text = "ПОДГОТОВКА ЛОКАЛЬНОГО МОЗГА";
        AppendLog("Получена команда включения приложения.");

        try
        {
            if (!_modelDownloads.AreModelsInstalled ||
                !await _modelDownloads.VerifyInstalledModelsAsync(token))
            {
                BrainStatusText.Text = "Загружаю и проверяю модели...";
                AppendLog("Локальные модели отсутствуют или требуют восстановления.");
                var progress = new Progress<ModelDownloadProgress>(item =>
                {
                    if (_closing || token.IsCancellationRequested) return;
                    var percent = item.Percent.HasValue ? $"{item.Percent.Value:0}%" :
                        $"{item.DownloadedBytes / 1024d / 1024d:0} МБ";
                    StatusText.Text = $"{item.Stage} — {percent}";
                });
                await _modelDownloads.EnsureModelsAsync(progress, token);
            }

            token.ThrowIfCancellationRequested();
            BrainStatusText.Text = "Запускаю нейросеть...";
            StatusText.Text = "ЗАГРУЖАЮ QWEN3-VL";
            await _runtime.StartAsync(token);

            token.ThrowIfCancellationRequested();
            _brainReady = true;
            _applicationEnabled = true;
            _screenCapture.StartContinuousCapture();
            _screenPreviewTimer.Start();
            _brainAgent.CameraEnabled = _settings.CameraEnabled;
            AppStateText.Text = "ПРИЛОЖЕНИЕ ВКЛЮЧЕНО";
            BrainStatusText.Text = "Qwen3-VL подключена · CPU / 2 потока";
            MicrophoneStatusText.Text = "Микрофон активен · контекстное распознавание обращений";
            StatusText.Text = "MOZG АКТИВЕН";
            StartApplicationButton.IsEnabled = false;
            StopApplicationButton.IsEnabled = true;
            AppendLog("Mozg включён. Модель готова, экран и микрофон активированы.");
            await UpdatePendingTaskButtonAsync();
            BeginContinuousListening();
        }
        catch (OperationCanceledException)
        {
            _applicationEnabled = false;
            _brainReady = false;
            AppStateText.Text = "ПРИЛОЖЕНИЕ ВЫКЛЮЧЕНО";
            BrainStatusText.Text = "Запуск отменён";
            MicrophoneStatusText.Text = "Не используется";
            StatusText.Text = "ЗАПУСК ОТМЕНЁН";
            StartApplicationButton.IsEnabled = true;
            StopApplicationButton.IsEnabled = false;
            AppendLog("Запуск Mozg отменён.");
        }
        catch (Exception ex)
        {
            _applicationEnabled = false;
            _brainReady = false;
            _screenPreviewTimer.Stop();
            try { await _screenCapture.StopContinuousCaptureAsync(); } catch { }
            try { await _runtime.StopAsync(); } catch { }
            AppStateText.Text = "ОШИБКА ЗАПУСКА";
            BrainStatusText.Text = "Не удалось запустить локальный мозг";
            MicrophoneStatusText.Text = "Не используется";
            StatusText.Text = "ОШИБКА";
            ResultText.Text = $"Не удалось включить Mozg: {ex.Message}";
            StartApplicationButton.IsEnabled = true;
            StopApplicationButton.IsEnabled = false;
            AppendLog(ex.ToString(), isError: true);
        }
        finally
        {
            _modelInstallOperation?.Dispose();
            _modelInstallOperation = null;
        }
    }

    private async void StopApplication_Click(object sender, RoutedEventArgs e) =>
        await StopApplicationAsync();

    private async Task StopApplicationAsync(bool waitForVoice = true)
    {
        var wasRunning = _applicationEnabled || _brainReady || _modelInstallOperation is not null;
        _applicationEnabled = false;
        _brainReady = false;

        _activeCommand?.Cancel();
        _voiceOperation?.Cancel();
        _modelInstallOperation?.Cancel();

        if (waitForVoice && _voiceTask is not null)
        {
            try { await _voiceTask; }
            catch (OperationCanceledException) { }
            _voiceTask = null;
        }

        _screenPreviewTimer.Stop();
        await _screenCapture.StopContinuousCaptureAsync();
        await _runtime.StopAsync();

        AppStateText.Text = "ПРИЛОЖЕНИЕ ВЫКЛЮЧЕНО";
        BrainStatusText.Text = _modelDownloads.AreModelsInstalled
            ? "Модели сохранены на накопителе"
            : "Модели ещё не загружены";
        MicrophoneStatusText.Text = "Микрофон отключён";
        StatusText.Text = "MOZG ВЫКЛЮЧЕН";
        StartApplicationButton.IsEnabled = true;
        StopApplicationButton.IsEnabled = false;
        ScreenDescription.Text = "Предпросмотр остановлен вместе с приложением.";
        if (wasRunning)
            AppendLog("Mozg выключен. Модель, микрофон и захват экрана остановлены.");
    }

    private void AppendLog(string message, bool isError = false)
    {
        if (_closing || string.IsNullOrWhiteSpace(message))
            return;

        var prefix = isError ? "[ОШИБКА]" : "[СОБЫТИЕ]";
        var line = $"[{DateTime.Now:HH:mm:ss}] {prefix} {message.Trim()}";
        ActivityLogText.AppendText(line + Environment.NewLine);

        if (ActivityLogText.Text.Length > 24_000)
            ActivityLogText.Text = ActivityLogText.Text[^18_000..];

        ActivityLogText.CaretIndex = ActivityLogText.Text.Length;
        ActivityLogScroll.ScrollToEnd();
    }

    private void BeginContinuousListening()
    {
        if (_voiceTask is { IsCompleted: false })
            return;

        _voiceOperation?.Dispose();
        _voiceOperation = new CancellationTokenSource();
        _voiceTask = ContinuousListeningLoopAsync(_voiceOperation.Token);
    }

    private async Task ContinuousListeningLoopAsync(CancellationToken cancellationToken)
    {
        // Microphone capture runs independently of Whisper and the intent classifier.
        // The small bounded queue absorbs normal inference delays without growing forever.
        var audioQueue = Channel.CreateBounded<string>(new BoundedChannelOptions(3)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true
        });
        var captureTask = CaptureAudioSegmentsAsync(audioQueue.Writer, cancellationToken);

        AppendLog("Контекстное прослушивание запущено. Ключевое слово не требуется.");

        try
        {
            await foreach (var wavPath in audioQueue.Reader.ReadAllAsync(cancellationToken))
            {
                try
                {
                    StatusText.Text = "РАСПОЗНАЮ РЕЧЬ";
                    var recognized = await _whisper.TranscribeRussianAsync(wavPath, cancellationToken);
                    if (string.IsNullOrWhiteSpace(recognized))
                        continue;

                    var context = await _memory.ReadContextAsync(recognized, 8, cancellationToken);
                    var intention = await _brainClient.ClassifyAddressedSpeechAsync(
                        recognized, context, cancellationToken);

                    if (!intention.IsAddressed || string.IsNullOrWhiteSpace(intention.Command))
                        continue;

                    var command = intention.Command.Trim();
                    AppendLog($"Распознано обращение к Mozg: {command}");

                    if (IsStopListeningCommand(command))
                    {
                        // This loop cannot await itself. Cancelling its token stops the producer.
                        await StopApplicationAsync(waitForVoice: false);
                        break;
                    }

                    CommandBox.Text = command;
                    ResultText.Text = $"Распознано обращение: {command}";
                    await ExecuteCommandAsync();
                    cancellationToken.ThrowIfCancellationRequested();
                    await Task.Delay(200, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (InvalidOperationException ex) when (
                    ex.Message.Contains("Не удалось распознать речь", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                catch (IOException ex) when (ex.Message.Contains("без текстового результата", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                catch (Exception ex)
                {
                    if (cancellationToken.IsCancellationRequested)
                        throw;

                    StatusText.Text = "ОШИБКА ПРОСЛУШИВАНИЯ";
                    MicrophoneStatusText.Text = "Ошибка распознавания или контекстного анализа";
                    AppendLog(ex.ToString(), isError: true);
                    await Task.Delay(1200, cancellationToken);
                }
                finally
                {
                    TryDeleteAudioFile(wavPath);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when the user turns Mozg off or closes the window.
        }
        finally
        {
            audioQueue.Writer.TryComplete();
            try { await captureTask; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { AppendLog(ex.ToString(), isError: true); }

            while (audioQueue.Reader.TryRead(out var pendingPath))
                TryDeleteAudioFile(pendingPath);
        }
    }

    private async Task CaptureAudioSegmentsAsync(
        ChannelWriter<string> writer,
        CancellationToken cancellationToken)
    {
        string? lastReportedError = null;
        var lastReportedAt = DateTimeOffset.MinValue;

        while (!cancellationToken.IsCancellationRequested && _applicationEnabled)
        {
            string? wavPath = null;
            try
            {
                StatusText.Text = "СЛУШАЮ МИКРОФОН";
                MicrophoneStatusText.Text = "Микрофон активен · слушаю речь";
                wavPath = await _microphone.RecordWavAsync(TimeSpan.FromSeconds(5), cancellationToken);

                // Queue this finished segment, then immediately capture the next one
                // while the consumer transcribes and classifies the previous segment.
                await writer.WriteAsync(wavPath, cancellationToken);
                wavPath = null;
            }
            catch (OperationCanceledException)
            {
                if (wavPath is not null) TryDeleteAudioFile(wavPath);
                throw;
            }
            catch (InvalidOperationException ex) when (
                ex.Message.Contains("слишком мало звука", StringComparison.OrdinalIgnoreCase))
            {
                if (wavPath is not null) TryDeleteAudioFile(wavPath);
            }
            catch (Exception ex)
            {
                if (wavPath is not null) TryDeleteAudioFile(wavPath);

                if (!string.Equals(lastReportedError, ex.Message, StringComparison.Ordinal) ||
                    DateTimeOffset.Now - lastReportedAt > TimeSpan.FromSeconds(30))
                {
                    lastReportedError = ex.Message;
                    lastReportedAt = DateTimeOffset.Now;
                    await Dispatcher.InvokeAsync(() => AppendLog(ex.ToString(), isError: true));
                }

                try { await Task.Delay(1500, cancellationToken); }
                catch (OperationCanceledException) { throw; }
            }
        }
    }

    private static void TryDeleteAudioFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool IsStopListeningCommand(string command)
    {
        var normalized = command.Trim().TrimEnd('.', '!', '?', ',', '—').ToLowerInvariant();
        return normalized is "стоп" or "остановись" or "выключи приложение" or
            "выключи мозг" or "останови mozg" or "перестань слушать" or
            "выключи прослушивание" or "не слушай" or "хватит слушать" ||
            normalized.Contains("перестань слушать", StringComparison.Ordinal) ||
            normalized.Contains("выключи приложение", StringComparison.Ordinal);
    }

    private async void CameraToggle_Click(object sender, RoutedEventArgs e)
    {
        _brainAgent.CameraEnabled = CameraEnabledCheckBox.IsChecked == true;
        _settings = _settings with { CameraEnabled = _brainAgent.CameraEnabled };
        await _settingsStore.SaveAsync(_settings);
        BrainStatusText.Text = _brainAgent.CameraEnabled
            ? "Камера включена для анализа задач"
            : "Камера отключена";
    }

    private async Task UpdatePendingTaskButtonAsync()
    {
        var pending = await _pendingTasks.LoadAsync();
        if (pending is null)
        {
            ResumeTaskButton.Visibility = Visibility.Collapsed;
            ResumeTaskButton.Content = "Нет незавершённых задач";
            return;
        }

        ResumeTaskButton.Visibility = Visibility.Visible;
        var goal = pending.Goal.Length > 58 ? pending.Goal[..58] + "…" : pending.Goal;
        ResumeTaskButton.Content = $"Продолжить задачу: {goal}";
    }

    private async void ResumeTask_Click(object sender, RoutedEventArgs e)
    {
        var pending = await _pendingTasks.LoadAsync();
        if (pending is null)
        {
            await UpdatePendingTaskButtonAsync();
            return;
        }
        if (!_brainReady)
        {
            ResultText.Text = "Чтобы продолжить задачу, сначала установи и запусти локальный мозг.";
            return;
        }

        CommandBox.Text = pending.Goal;
        await ExecuteCommandAsync();
        await UpdatePendingTaskButtonAsync();
    }

    private async void Execute_Click(object sender, RoutedEventArgs e) => await ExecuteCommandAsync();

    private async void CommandBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            await ExecuteCommandAsync();
        }
    }

    private async Task ExecuteCommandAsync()
    {
        if (!_applicationEnabled || !_brainReady)
        {
            ResultText.Text = "Сначала нажми «Включить приложение». Пока Mozg выключен, микрофон и управление компьютером не работают.";
            AppendLog("Команда не выполнена: приложение выключено.");
            return;
        }

        var command = CommandBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(command)) return;

        _activeCommand?.Cancel();
        _activeCommand?.Dispose();
        _activeCommand = new CancellationTokenSource();
        var token = _activeCommand.Token;

        StatusText.Text = "MOZG ОБДУМЫВАЕТ ЗАДАЧУ";
        ResultText.Text = "Смотрю на экран и анализирую задачу…";
        AppendLog($"Получена команда: {command}");

        try
        {
            string result;
            if (_brainReady)
            {
                var progress = new Progress<string>(message =>
                {
                    if (!_closing && !token.IsCancellationRequested)
                        StatusText.Text = message;
                });
                result = await _brainAgent.RunTaskAsync(command, progress, token);
            }
            else
            {
                result = await _agent.ExecuteAsync(command, token);
            }

            ResultText.Text = result;
            StatusText.Text = "ГОТОВО";
            AppendLog("Задача обработана. Ответ выведен в окно.");
            if ((_brainReady && _brainAgent.LastActionChangedScreen) || (!_brainReady && _agent.LastActionChangedScreen))
                await RefreshScreenAsync();
            await UpdatePendingTaskButtonAsync();
        }
        catch (OperationCanceledException)
        {
            ResultText.Text = "Команда остановлена. Если цель не завершена, её можно продолжить после перезапуска.";
            StatusText.Text = "Остановлено";
            await UpdatePendingTaskButtonAsync();
        }
        catch (Exception ex)
        {
            ResultText.Text = $"Ошибка: {ex.Message}";
            StatusText.Text = "ОШИБКА";
            AppendLog(ex.ToString(), isError: true);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshScreenAsync();

    private void UpdateLiveScreenPreview()
    {
        try
        {
            using var frame = _screenCapture.GetLatestFrame();
            if (frame is null) return;

            using var stream = new MemoryStream();
            frame.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            ScreenImage.Source = image;

            var bounds = _screenCapture.GetVirtualScreenBounds();
            ScreenMeta.Text = $"{bounds.Width} × {bounds.Height} · live 25 FPS";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            // Keep the last good preview while the desktop is temporarily unavailable.
        }
    }

    private async Task RefreshScreenAsync()
    {
        if (!_applicationEnabled)
        {
            StatusText.Text = "ВКЛЮЧИ MOZG ДЛЯ ЗАХВАТА ЭКРАНА";
            return;
        }

        try
        {
            StatusText.Text = "Получаю изображение экрана…";
            var capture = await Task.Run(() => _screenCapture.Capture());
            if (File.Exists(capture.FilePath))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(capture.FilePath);
                image.EndInit();
                ScreenImage.Source = image;
                ScreenMeta.Text = $"{capture.Width} × {capture.Height}";
            }

            var elements = await Task.Run(() => _uiAutomation.GetVisibleElements(35));
            ScreenDescription.Text = elements.Count == 0
                ? "Снимок получен. Windows UI Automation не вернул видимые подписанные элементы."
                : "Обнаруженные элементы: " + string.Join(" • ", elements.Take(12).Select(x => x.Name));
            StatusText.Text = "Экран обновлён";
        }
        catch (Exception ex)
        {
            StatusText.Text = "НЕ УДАЛОСЬ ПОЛУЧИТЬ ЭКРАН";
            ResultText.Text = ex.Message;
            AppendLog(ex.ToString(), isError: true);
        }
    }

    private void Windows_Click(object sender, RoutedEventArgs e)
    {
        var windows = _windows.GetOpenWindows();
        ResultText.Text = windows.Count == 0 ? "Не найдено окон с заголовками."
            : string.Join(Environment.NewLine, windows.Select((w, i) => $"{i + 1}. {w.Title}"));
    }

}
