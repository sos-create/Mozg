using System.Diagnostics;
using System.Windows.Forms;
using Mozg.Platform;

namespace Mozg.Core;

public sealed class BrainActionExecutor
{
    private readonly DesktopInputService _input;
    private readonly WindowService _windows;
    private readonly UiAutomationService _uiAutomation;

    public BrainActionExecutor(DesktopInputService input, WindowService windows, UiAutomationService uiAutomation)
    {
        _input = input;
        _windows = windows;
        _uiAutomation = uiAutomation;
    }

    public async Task<string> ExecuteAsync(BrainAction action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (action.Type.Trim().ToLowerInvariant())
        {
            case "click":
                _input.Click(action.X, action.Y);
                return $"Щелчок мышью выполнен в точке {action.X},{action.Y}.";

            case "double_click":
                _input.Click(action.X, action.Y, count: 2);
                return $"Двойной щелчок выполнен в точке {action.X},{action.Y}.";

            case "type":
                if (string.IsNullOrEmpty(action.Text)) return "Модель не указала текст.";
                _input.TypeText(action.Text);
                return $"Введено {action.Text.Length} символов.";

            case "key":
                if (string.IsNullOrWhiteSpace(action.Combo)) return "Модель не указала клавиши.";
                _input.PressKeyCombo(action.Combo);
                return $"Нажата комбинация {action.Combo}.";

            case "scroll":
                var direction = action.Direction.Equals("up", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                _input.Scroll(direction * Math.Clamp(action.Steps, 1, 10));
                return direction > 0 ? "Прокрутка вверх выполнена." : "Прокрутка вниз выполнена.";

            case "element":
                if (_uiAutomation.TryInvokeByName(action.Name, _input, out var message))
                    return message;
                return $"Элемент не был активирован: {message}";

            case "open_app":
                return OpenAllowedApplication(action.Target);

            case "open_url":
                return OpenWebAddress(action.Url);

            case "search_web":
                if (string.IsNullOrWhiteSpace(action.Text)) return "Модель не указала поисковый запрос.";
                var query = Uri.EscapeDataString(action.Text);
                Process.Start(new ProcessStartInfo($"https://www.google.com/search?q={query}") { UseShellExecute = true });
                return $"Открыл поиск: {action.Text}";

            case "wait":
                var milliseconds = Math.Clamp(action.Milliseconds, 100, 8000);
                await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
                return $"Подождал {milliseconds} мс.";

            default:
                return $"Действие «{action.Type}» не разрешено в текущей версии.";
        }
    }

    private static string OpenAllowedApplication(string target)
    {
        var executable = target.Trim().ToLowerInvariant() switch
        {
            "notepad" or "блокнот" => "notepad.exe",
            "calculator" or "калькулятор" => "calc.exe",
            "explorer" or "проводник" => "explorer.exe",
            "taskmgr" or "диспетчер задач" => "taskmgr.exe",
            "paint" or "паинт" => "mspaint.exe",
            "browser" or "браузер" => "https://www.google.com",
            _ => null
        };
        if (executable is null)
            return $"Приложение «{target}» не входит в список разрешённых для запуска.";
        Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
        return $"Открыл приложение: {target}.";
    }

    private static string OpenWebAddress(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return "Отклонён адрес: разрешены только обычные HTTP/HTTPS-ссылки.";

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        return $"Открыл страницу: {uri.Host}.";
    }
}
