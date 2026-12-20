using System.Diagnostics;
using System.Windows.Forms;
using Mozg.Platform;

namespace Mozg.Core;

public sealed class BrainActionExecutor
{
    private readonly DesktopInputService _input;
    private readonly WindowService _windows;
    private readonly UiAutomationService _uiAutomation;
    private readonly ScreenCaptureService _screenCapture;
    private readonly WebResearchService _webResearch;

    public BrainActionExecutor(DesktopInputService input, WindowService windows, UiAutomationService uiAutomation,
        ScreenCaptureService screenCapture, WebResearchService webResearch)
    {
        _input = input;
        _windows = windows;
        _uiAutomation = uiAutomation;
        _screenCapture = screenCapture;
        _webResearch = webResearch;
    }

    public async Task<string> ExecuteAsync(BrainAction action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (action.Type.Trim().ToLowerInvariant())
        {
            case "click":
            case "double_click":
                var bounds = _screenCapture.GetVirtualScreenBounds();
                if (action.X < 0 || action.Y < 0 || action.X >= bounds.Width || action.Y >= bounds.Height)
                    return $"Координаты ({action.X},{action.Y}) находятся за пределами снимка экрана.";
                var absoluteX = bounds.Left + action.X;
                var absoluteY = bounds.Top + action.Y;
                if (IsSensitiveTarget(absoluteX, absoluteY))
                    return "Остановил клик: рядом находится элемент, связанный с удалением, оплатой, покупкой, отправкой или публикацией. Нужна отдельная явная команда пользователя.";
                var doubleClick = action.Type.Equals("double_click", StringComparison.OrdinalIgnoreCase);
                _input.Click(absoluteX, absoluteY, count: doubleClick ? 2 : 1);
                return $"{(doubleClick ? "Двойной щелчок" : "Щелчок")} мышью выполнен в точке снимка {action.X},{action.Y}.";

            case "type":
                if (string.IsNullOrEmpty(action.Text)) return "Модель не указала текст.";
                _input.TypeText(action.Text);
                return $"Введено {action.Text.Length} символов.";

            case "key":
                if (string.IsNullOrWhiteSpace(action.Combo)) return "Модель не указала клавиши.";
                if (IsBlockedShortcut(action.Combo))
                    return $"Остановлена потенциально опасная комбинация клавиш: {action.Combo}.";
                _input.PressKeyCombo(action.Combo);
                return $"Нажата комбинация {action.Combo}.";

            case "hold_keys":
                if (string.IsNullOrWhiteSpace(action.Combo)) return "Модель не указала клавиши для удержания.";
                if (!IsSafeGameKeyCombo(action.Combo)) return $"Комбинация «{action.Combo}» не разрешена для удержания.";
                await _input.HoldKeyComboAsync(action.Combo, action.Milliseconds, cancellationToken).ConfigureAwait(false);
                return $"Удерживал {action.Combo} {Math.Clamp(action.Milliseconds, 100, 1800)} мс.";

            case "mouse_move":
                _input.MoveMouseRelative(action.X, action.Y);
                return $"Камера/указатель перемещены относительно на {Math.Clamp(action.X, -1000, 1000)},{Math.Clamp(action.Y, -1000, 1000)}.";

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
                return await _webResearch.SearchAsync(action.Text, cancellationToken).ConfigureAwait(false);

            case "read_url":
                if (string.IsNullOrWhiteSpace(action.Url)) return "Модель не указала адрес страницы.";
                return await _webResearch.ReadPageAsync(action.Url, cancellationToken).ConfigureAwait(false);

            case "wait":
                var milliseconds = Math.Clamp(action.Milliseconds, 100, 8000);
                await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
                return $"Подождал {milliseconds} мс.";

            default:
                return $"Действие «{action.Type}» не разрешено в текущей версии.";
        }
    }


    private bool IsSensitiveTarget(int x, int y)
    {
        string[] sensitiveWords = ["удалить", "delete", "remove", "оплатить", "pay", "купить", "buy",
            "заказать", "purchase", "отправить", "send", "publish", "опубликовать", "подтвердить оплату"];
        foreach (var element in _uiAutomation.GetVisibleElements(250))
        {
            if (!sensitiveWords.Any(word => element.Name.Contains(word, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (x >= element.X && x <= element.X + element.Width &&
                y >= element.Y && y <= element.Y + element.Height)
                return true;
        }
        return false;
    }

    private static bool IsSafeGameKeyCombo(string combo)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "w", "a", "s", "d", "space", "пробел", "shift", "ctrl",
            "q", "e", "r", "f", "c", "z", "x", "1", "2", "3", "4", "5", "6", "7", "8", "9"
        };
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length is > 0 and <= 3 && parts.All(allowed.Contains);
    }

    private static bool IsBlockedShortcut(string combo)
    {
        var normalized = combo.Replace(" ", "").ToLowerInvariant();
        return normalized is "win+r" or "windows+r" or "shift+delete" or "ctrl+alt+delete" or
            "control+alt+delete" or "alt+f4" or "win+x";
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
