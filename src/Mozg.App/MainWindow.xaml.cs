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
    private CancellationTokenSource? _activeCommand;

    public MainWindow()
    {
        InitializeComponent();
        _agent = new AgentCommandProcessor(_screenCapture, _windows, _uiAutomation, _memory);
        Loaded += async (_, _) =>
        {
            await RefreshScreenAsync();
            StatusText.Text = "Mozg запущен. Управление выполняется локально.";
        };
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
        StatusText.Text = "Выполняю…";
        ResultText.Text = "Обработка команды…";

        try
        {
            var result = await _agent.ExecuteAsync(command, _activeCommand.Token);
            ResultText.Text = result;
            StatusText.Text = "Готово";
            if (_agent.LastActionChangedScreen) await RefreshScreenAsync();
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
