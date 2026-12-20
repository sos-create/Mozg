using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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
    private readonly SpeechOutputService _speaker = new();
    private readonly WhisperCliService _whisper;
    private readonly LlamaRuntimeService _runtime;
    private readonly AgentBrainService _brainAgent;
    private CancellationTokenSource? _activeCommand;
    private CancellationTokenSource? _voiceOperation;
    private CancellationTokenSource? _modelInstallOperation;
    private bool _brainReady;
    private bool _closing;
    private readonly DispatcherTimer _screenPreviewTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };

    public MainWindow()
    {
        InitializeComponent();

        SetDownloadButtonLabel();
        _screenPreviewTimer.Tick += (_, _) => UpdateLiveScreenPreview();

        _agent = new AgentCommandProcessor(_screenCapture, _windows, _uiAutomation, _memory);
        _whisper = new WhisperCliService(_modelDownloads);
        _runtime = new LlamaRuntimeService(_modelDownloads);
        var brainClient = new LocalBrainClient(_runtime);
        var webResearch = new WebResearchService();
        var actionExecutor = new BrainActionExecutor(new DesktopInputService(), _windows, _uiAutomation, _screenCapture, webResearch);
        _brainAgent = new AgentBrainService(brainClient, _screenCapture, _uiAutomation, actionExecutor,
            _memory, _skills, _camera, _knowledge, _pendingTasks);

        Loaded += async (_, _) =>
        {
            _screenCapture.StartContinuousCapture();
            _screenPreviewTimer.Start();
            _settings = await _settingsStore.LoadAsync();
            CameraEnabledCheckBox.IsChecked = _settings.CameraEnabled;
            ListenContinuouslyCheckBox.IsChecked = false;
            _brainAgent.CameraEnabled = _settings.CameraEnabled;
            await RefreshScreenAsync();
            await UpdatePendingTaskButtonAsync();
            await InitializeBrainIfPresentAsync();
            _brainAgent.CameraEnabled = _settings.CameraEnabled;
            if (_settings.ContinuousListeningEnabled && _brainReady)
            {
                ListenContinuouslyCheckBox.IsChecked = true;
                BeginContinuousListening();
            }
            if (!_brainReady)
                StatusText.Text = "Mozg готов. Установи локальный мозг для понимания задач и экрана.";
        };

        Closed += async (_, _) =>
        {
            _closing = true;
            _screenPreviewTimer.Stop();
            await _screenCapture.StopContinuousCaptureAsync();
            _screenCapture.Dispose();
            _activeCommand?.Cancel();
            _voiceOperation?.Cancel();
            _modelInstallOperation?.Cancel();
            await _runtime.DisposeAsync();
        };
    }

    private void SetDownloadButtonLabel() =>
        InstallBrainButton.Content = $"Загрузить мозг (~{_modelDownloads.TotalDownloadGb:0.00} ГБ)";

    private async Task InitializeBrainIfPresentAsync()
    {
        SetDownloadButtonLabel();
        if (!_modelDownloads.AreModelsInstalled)
        {
            BrainStatusText.Text = "Модели не установлены";
            InstallBrainButton.IsEnabled = true;
            return;
        }

        try
        {
            BrainStatusText.Text = "Проверяю контрольные суммы моделей…";
            if (!await _modelDownloads.VerifyInstalledModelsAsync())
            {
                BrainStatusText.Text = "Модель повреждена — требуется восстановление";
                InstallBrainButton.Content = "Восстановить модели";
                InstallBrainButton.IsEnabled = true;
                return;
            }

            BrainStatusText.Text = "Загружаю локальную модель…";
            StatusText.Text = "Запускаю локальный искусственный мозг…";
            InstallBrainButton.IsEnabled = false;
            await _runtime.StartAsync();
            _brainReady = true;
            InstallBrainButton.Content = "Мозг подключён";
            BrainStatusText.Text = "Локальный мозг работает в лёгком CPU-режиме (2 потока)";
            StatusText.Text = "Мозг загружен. Можно ставить задачи обычным языком.";
        }
        catch (Exception ex)
        {
            InstallBrainButton.IsEnabled = true;
            BrainStatusText.Text = "Модель не запустилась";
            StatusText.Text = "Ошибка запуска локального мозга";
            ResultText.Text = ex.Message;
        }
    }

    private async void InstallBrain_Click(object sender, RoutedEventArgs e)
    {
        if (_brainReady || InstallBrainButton.IsEnabled == false)
            return;

        _modelInstallOperation?.Cancel();
        _modelInstallOperation?.Dispose();
        _modelInstallOperation = new CancellationTokenSource();
        var installToken = _modelInstallOperation.Token;

        InstallBrainButton.IsEnabled = false;
        InstallBrainButton.Content = "Подготовка…";
        StatusText.Text = $"Скачиваю модели (около {_modelDownloads.TotalDownloadGb:0.00} ГБ)…";
        BrainStatusText.Text = "Загрузка локальных моделей";

        try
        {
            var progress = new Progress<ModelDownloadProgress>(p =>
            {
                if (_closing || installToken.IsCancellationRequested) return;
                var percent = p.Percent.HasValue ? $"{p.Percent.Value:0}%" : $"{p.DownloadedBytes / 1024d / 1024d:0} МБ";
                InstallBrainButton.Content = $"Загрузка {percent}";
                StatusText.Text = $"{p.Stage} — {p.DownloadedBytes / 1024d / 1024d:0} МБ";
            });

            _activeCommand?.Cancel();
            _voiceOperation?.Cancel();
            await _modelDownloads.EnsureModelsAsync(progress, installToken);
            InstallBrainButton.Content = "Запускаю мозг…";
            BrainStatusText.Text = "Модели установлены, запуск…";
            await _runtime.StartAsync(installToken);

            _brainReady = true;
            InstallBrainButton.Content = "Мозг подключён";
            BrainStatusText.Text = "Локальный мозг работает в лёгком CPU-режиме (2 потока)";
            StatusText.Text = "Мозг загружен. Теперь можно давать задачи обычным языком.";
            ResultText.Text = "Локальная мультимодальная модель установлена и запущена. Mozg анализирует снимки экрана и выбирает следующие действия.";
            if (_settings.ContinuousListeningEnabled)
            {
                ListenContinuouslyCheckBox.IsChecked = true;
                BeginContinuousListening();
            }
        }
        catch (OperationCanceledException)
        {
            InstallBrainButton.IsEnabled = true;
            SetDownloadButtonLabel();
            BrainStatusText.Text = "Загрузка остановлена; частично скачанные файлы сохранены для продолжения.";
            StatusText.Text = "Загрузка локальных моделей отменена";
            ResultText.Text = "Остановлено. При следующей загрузке Mozg продолжит с сохранённых временных файлов.";
        }
        catch (Exception ex)
        {
            InstallBrainButton.IsEnabled = true;
            InstallBrainButton.Content = "Повторить загрузку";
            BrainStatusText.Text = "Ошибка установки модели";
            StatusText.Text = "Не удалось подготовить локальный мозг";
            ResultText.Text = ex.Message;
        }
        finally
        {
            _modelInstallOperation?.Dispose();
            _modelInstallOperation = null;
        }
    }

    private async void Microphone_Click(object sender, RoutedEventArgs e)
    {
        if (!_modelDownloads.AreModelsInstalled || !_brainReady)
        {
            ResultText.Text = "Сначала установи и запусти локальный мозг.";
            return;
        }

        ListenContinuouslyCheckBox.IsChecked = false;
        _settings = _settings with { ContinuousListeningEnabled = false };
        await _settingsStore.SaveAsync(_settings);
        _voiceOperation?.Cancel();
        _voiceOperation?.Dispose();
        _voiceOperation = new CancellationTokenSource();
        var token = _voiceOperation.Token;

        try
        {
            StatusText.Text = "Слушаю микрофон 8 секунд…";
            ResultText.Text = "Говори. После записи Mozg распознает речь и выполнит задачу.";
            var wavPath = await _microphone.RecordWavAsync(TimeSpan.FromSeconds(8), token);
            StatusText.Text = "Распознаю русскую речь локально…";
            var recognized = await _whisper.TranscribeRussianAsync(wavPath, token);
            CommandBox.Text = recognized;
            ResultText.Text = $"Распознано: {recognized}";
            await ExecuteCommandAsync();
            if (!token.IsCancellationRequested && !string.IsNullOrWhiteSpace(ResultText.Text))
                await _speaker.SpeakRussianAsync(ResultText.Text, token);
        }
        catch (OperationCanceledException)
        {
            ResultText.Text = "Запись или распознавание остановлено.";
            StatusText.Text = "Остановлено";
        }
        catch (Exception ex)
        {
            ResultText.Text = $"Ошибка микрофона: {ex.Message}";
            StatusText.Text = "Микрофон недоступен";
        }
    }

    private async void ContinuousListening_Click(object sender, RoutedEventArgs e)
    {
        if (ListenContinuouslyCheckBox.IsChecked != true)
        {
            _voiceOperation?.Cancel();
            _settings = _settings with { ContinuousListeningEnabled = false };
            await _settingsStore.SaveAsync(_settings);
            StatusText.Text = "Постоянное прослушивание выключено";
            return;
        }

        if (!_modelDownloads.AreModelsInstalled || !_brainReady)
        {
            ListenContinuouslyCheckBox.IsChecked = false;
            _settings = _settings with { ContinuousListeningEnabled = false };
            await _settingsStore.SaveAsync(_settings);
            ResultText.Text = "Сначала установи и запусти локальный мозг.";
            return;
        }

        _settings = _settings with { ContinuousListeningEnabled = true };
        await _settingsStore.SaveAsync(_settings);
        BeginContinuousListening();
    }

    private void BeginContinuousListening()
    {
        _voiceOperation?.Cancel();
        _voiceOperation?.Dispose();
        _voiceOperation = new CancellationTokenSource();
        _ = ContinuousListeningLoopAsync(_voiceOperation.Token);
    }

    private async Task ContinuousListeningLoopAsync(CancellationToken cancellationToken)
    {
        StatusText.Text = "Постоянное прослушивание включено. Начинай фразу со слова «Мозг».";
        BrainStatusText.Text = "Ожидаю обращение «Мозг»";

        while (!cancellationToken.IsCancellationRequested && ListenContinuouslyCheckBox.IsChecked == true)
        {
            try
            {
                StatusText.Text = "Слушаю микрофон…";
                var wavPath = await _microphone.RecordWavAsync(TimeSpan.FromSeconds(5), cancellationToken);
                StatusText.Text = "Распознаю речь…";
                var recognized = await _whisper.TranscribeRussianAsync(wavPath, cancellationToken);
                if (!TryGetWakeWordCommand(recognized, out var command))
                    continue;

                if (string.IsNullOrWhiteSpace(command))
                {
                    BrainStatusText.Text = "Слышу тебя. Жду команду.";
                    continue;
                }

                if (IsStopListeningCommand(command))
                {
                    ListenContinuouslyCheckBox.IsChecked = false;
                    _settings = _settings with { ContinuousListeningEnabled = false };
                    await _settingsStore.SaveAsync(_settings, cancellationToken);
                    await _speaker.SpeakRussianAsync("Хорошо, перестаю слушать.", cancellationToken);
                    break;
                }

                CommandBox.Text = command;
                ResultText.Text = $"Распознано: {command}";
                await ExecuteCommandAsync();
                cancellationToken.ThrowIfCancellationRequested();

                var spokenReply = ResultText.Text.Trim();
                if (!string.IsNullOrWhiteSpace(spokenReply))
                {
                    StatusText.Text = "Отвечаю голосом…";
                    await _speaker.SpeakRussianAsync(spokenReply, cancellationToken);
                }
                await Task.Delay(350, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (InvalidOperationException ex) when (
                ex.Message.Contains("слишком мало звука", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("Не удалось распознать речь", StringComparison.OrdinalIgnoreCase))
            {
                // A quiet five-second segment is normal while waiting for the wake word.
                continue;
            }
            catch (IOException ex) when (ex.Message.Contains("без текстового результата", StringComparison.OrdinalIgnoreCase))
            {
                // A completely silent segment can produce no transcript file.
                continue;
            }
            catch (Exception ex)
            {
                ResultText.Text = $"Ошибка голосового режима: {ex.Message}";
                StatusText.Text = "Голосовой режим приостановлен из-за ошибки";
                try { await Task.Delay(1200, cancellationToken); }
                catch (OperationCanceledException) { break; }
            }
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            ListenContinuouslyCheckBox.IsChecked = false;
            _settings = _settings with { ContinuousListeningEnabled = false };
            try { await _settingsStore.SaveAsync(_settings); } catch (IOException) { }
            StatusText.Text = "Постоянное прослушивание выключено";
            BrainStatusText.Text = "Камера: " + (_brainAgent.CameraEnabled ? "включена" : "отключена");
        }
    }

    private static bool TryGetWakeWordCommand(string recognized, out string command)
    {
        var text = recognized.Trim().TrimStart(' ', ',', '.', '!', '?', ':', ';', '-', '—');
        if (text.StartsWith("мозг", StringComparison.OrdinalIgnoreCase))
        {
            command = text[4..].TrimStart(' ', ',', '.', '!', '?', ':', ';', '-', '—');
            return true;
        }

        if (text.StartsWith("mozg", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("moz", StringComparison.OrdinalIgnoreCase))
        {
            var length = text.StartsWith("mozg", StringComparison.OrdinalIgnoreCase) ? 4 : 3;
            command = text[length..].TrimStart(' ', ',', '.', '!', '?', ':', ';', '-', '—');
            return true;
        }

        command = "";
        return false;
    }

    private static bool IsStopListeningCommand(string command)
    {
        var normalized = command.Trim().TrimEnd('.', '!', '?', ',', '—').ToLowerInvariant();
        return normalized is "стоп" or "остановись" or "перестань слушать" or
            "выключи прослушивание" or "не слушай" or "хватит слушать";
    }

    private async void Speak_Click(object sender, RoutedEventArgs e)
    {
        var text = ResultText.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        try
        {
            StatusText.Text = "Озвучиваю ответ…";
            await _speaker.SpeakRussianAsync(text);
            StatusText.Text = "Готово";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось озвучить ответ";
            ResultText.Text = ex.Message;
        }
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
        var command = CommandBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(command)) return;

        _activeCommand?.Cancel();
        _activeCommand?.Dispose();
        _activeCommand = new CancellationTokenSource();
        var token = _activeCommand.Token;

        StatusText.Text = _brainReady ? "Mozg обдумывает задачу…" : "Выполняю известную команду…";
        ResultText.Text = _brainReady ? "Смотрю на экран и планирую действия…" : "Обработка команды…";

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
            StatusText.Text = "Готово";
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
            StatusText.Text = "Ошибка";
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
            StatusText.Text = "Не удалось получить экран";
            ResultText.Text = ex.Message;
        }
    }

    private void Windows_Click(object sender, RoutedEventArgs e)
    {
        var windows = _windows.GetOpenWindows();
        ResultText.Text = windows.Count == 0 ? "Не найдено окон с заголовками."
            : string.Join(Environment.NewLine, windows.Select((w, i) => $"{i + 1}. {w.Title}"));
    }

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        _activeCommand?.Cancel();
        _voiceOperation?.Cancel();
        _modelInstallOperation?.Cancel();
        ListenContinuouslyCheckBox.IsChecked = false;
        _settings = _settings with { ContinuousListeningEnabled = false };
        await _settingsStore.SaveAsync(_settings);
        StatusText.Text = "Запрошена остановка команды";
    }
}
