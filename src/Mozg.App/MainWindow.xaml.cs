using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Mozg.Core;
using Mozg.Platform;

namespace Mozg;

public partial class MainWindow : Window
{
    private readonly ScreenCaptureService _screenCapture = new();
    private readonly WindowService _windows = new();
    private readonly UiAutomationService _uiAutomation = new();
    private readonly AgentMemoryStore _memory = new();
    private readonly AgentCommandProcessor _agent;
    private readonly ModelDownloadService _modelDownloads = new();
    private readonly LlamaRuntimeService _runtime;
    private readonly AgentBrainService _brainAgent;
    private CancellationTokenSource? _activeCommand;
    private bool _brainReady;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();

        _agent = new AgentCommandProcessor(_screenCapture, _windows, _uiAutomation, _memory);
        _runtime = new LlamaRuntimeService(_modelDownloads);
        var brainClient = new LocalBrainClient(_runtime);
        var actionExecutor = new BrainActionExecutor(new DesktopInputService(), _windows, _uiAutomation, _screenCapture);
        _brainAgent = new AgentBrainService(brainClient, _screenCapture, _uiAutomation, actionExecutor, _memory);

        Loaded += async (_, _) =>
        {
            await RefreshScreenAsync();
            await InitializeBrainIfPresentAsync();
            if (!_brainReady)
                StatusText.Text = "Mozg готов. Установи локальный мозг для понимания задач и экрана.";
        };

        Closed += async (_, _) =>
        {
            _closing = true;
            _activeCommand?.Cancel();
            await _runtime.DisposeAsync();
        };
    }

    private async Task InitializeBrainIfPresentAsync()
    {
        if (!_modelDownloads.AreModelsInstalled)
        {
            BrainStatusText.Text = "Модель не установлена";
            InstallBrainButton.IsEnabled = true;
            return;
        }

        try
        {
            BrainStatusText.Text = "Загружаю локальную модель…";
            StatusText.Text = "Запускаю локальный искусственный мозг…";
            InstallBrainButton.IsEnabled = false;
            await _runtime.StartAsync();
            _brainReady = true;
            InstallBrainButton.Content = "Мозг подключён";
            BrainStatusText.Text = "Локальный мозг работает";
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

        InstallBrainButton.IsEnabled = false;
        InstallBrainButton.Content = "Подготовка…";
        StatusText.Text = "Скачиваю модель и модуль зрения (около 1,6 ГБ)…";
        BrainStatusText.Text = "Загрузка модели";

        try
        {
            var progress = new Progress<ModelDownloadProgress>(p =>
            {
                if (_closing) return;
                var percent = p.Percent.HasValue ? $"{p.Percent.Value:0}%" : $"{p.DownloadedBytes / 1024d / 1024d:0} МБ";
                InstallBrainButton.Content = $"Загрузка {percent}";
                StatusText.Text = $"{p.Stage} — {p.DownloadedBytes / 1024d / 1024d:0} МБ";
            });

            _activeCommand?.Cancel();
            await _modelDownloads.EnsureModelsAsync(progress, CancellationToken.None);
            InstallBrainButton.Content = "Запускаю мозг…";
            BrainStatusText.Text = "Модели установлены, запуск…";
            await _runtime.StartAsync();

            _brainReady = true;
            InstallBrainButton.Content = "Мозг подключён";
            BrainStatusText.Text = "Локальный мозг работает";
            StatusText.Text = "Мозг загружен. Теперь можно давать задачи обычным языком.";
            ResultText.Text = "Локальная мультимодальная модель установлена и запущена. Mozg может анализировать снимки экрана и выбирать следующие действия.";
        }
        catch (Exception ex)
        {
            InstallBrainButton.IsEnabled = true;
            InstallBrainButton.Content = "Повторить загрузку";
            BrainStatusText.Text = "Ошибка установки модели";
            StatusText.Text = "Не удалось подготовить локальный мозг";
            ResultText.Text = ex.Message;
        }
    }

    private async void Execute_Click(object sender, RoutedEventArgs e) => await ExecuteCommandAsync();

    private async void CommandBox_KeyDown(object sender, KeyEventArgs e)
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
        }
        catch (OperationCanceledException)
        {
            ResultText.Text = "Команда остановлена.";
            StatusText.Text = "Остановлено";
        }
        catch (Exception ex)
        {
            ResultText.Text = $"Ошибка: {ex.Message}";
            StatusText.Text = "Ошибка";
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshScreenAsync();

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

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _activeCommand?.Cancel();
        StatusText.Text = "Запрошена остановка команды";
    }
}
