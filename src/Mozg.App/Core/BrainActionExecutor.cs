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

    public BrainActionExecutor(
        DesktopInputService input,
        WindowService windows,
        UiAutomationService uiAutomation,
        ScreenCaptureService screenCapture,
        WebResearchService webResearch)
    {
        _input = input;
        _windows = windows;
        _uiAutomation = uiAutomation;
        _screenCapture = screenCapture;
        _webResearch = webResearch;
    }

    public async Task<ActionExecutionResult> ExecuteAsync(
        BrainAction action,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            switch (action.Type.Trim().ToLowerInvariant())
            {
                case "click":
                case "double_click":
                {
                    var bounds = _screenCapture.GetVirtualScreenBounds();
                    if (action.X < 0 || action.Y < 0 || action.X >= bounds.Width || action.Y >= bounds.Height)
                        return ActionExecutionResult.Failure(
                            $"Координаты ({action.X},{action.Y}) находятся за пределами снимка экрана.");

                    var absoluteX = bounds.Left + action.X;
                    var absoluteY = bounds.Top + action.Y;
                    if (IsSensitiveTarget(absoluteX, absoluteY, out var sensitiveContext) &&
                        !RequestSensitiveActionApproval(
                            $"Mozg собирается активировать «{sensitiveContext}». Это похоже на отправку, публикацию или финансовую операцию. Разрешить только это действие?"))
                        return ActionExecutionResult.Failure("Действие отменено: пользователь не дал согласие.");

                    var doubleClick = action.Type.Equals("double_click", StringComparison.OrdinalIgnoreCase);
                    _input.Click(absoluteX, absoluteY, count: doubleClick ? 2 : 1);
                    return ActionExecutionResult.Success(
                        $"{(doubleClick ? "Двойной щелчок" : "Щелчок")} мышью выполнен в точке снимка {action.X},{action.Y}.");
                }

                case "type":
                    if (string.IsNullOrEmpty(action.Text))
                        return ActionExecutionResult.Failure("Модель не указала текст.");
                    if (_uiAutomation.IsFocusedPasswordField(out var passwordField))
                        return ActionExecutionResult.Failure($"Ввод заблокирован: в фокусе поле пароля «{passwordField}». Ввод паролей выполняй вручную.");
                    _input.TypeText(action.Text);
                    return ActionExecutionResult.Success($"Введено {action.Text.Length} символов.");

                case "key":
                    if (string.IsNullOrWhiteSpace(action.Combo))
                        return ActionExecutionResult.Failure("Модель не указала клавиши.");
                    if (_uiAutomation.IsFocusedPasswordField(out var keyPasswordField))
                        return ActionExecutionResult.Failure($"Нажатие клавиш заблокировано: в фокусе поле пароля «{keyPasswordField}». Ввод паролей выполняй вручную.");
                    if (IncludesEnterKey(action.Combo) &&
                        _uiAutomation.IsFocusedElementSensitive(out var focusedContext) &&
                        !RequestSensitiveActionApproval(
                            $"Mozg собирается выполнить действие в области «{focusedContext}», похожее на отправку/публикацию/оплату. Разрешить?"))
                        return ActionExecutionResult.Failure("Отправка или подтверждение отменены пользователем.");
                    _input.PressKeyCombo(action.Combo);
                    return ActionExecutionResult.Success($"Нажата комбинация {action.Combo}.");

                case "hold_keys":
                    if (string.IsNullOrWhiteSpace(action.Combo))
                        return ActionExecutionResult.Failure("Модель не указала клавиши для удержания.");
                    if (!IsSafeGameKeyCombo(action.Combo))
                        return ActionExecutionResult.Failure($"Комбинация «{action.Combo}» не разрешена для удержания.");
                    if (_uiAutomation.IsFocusedPasswordField(out var holdPasswordField))
                        return ActionExecutionResult.Failure($"Удержание клавиш заблокировано: в фокусе поле пароля «{holdPasswordField}». Ввод паролей выполняй вручную.");
                    await _input.HoldKeyComboAsync(action.Combo, action.Milliseconds, cancellationToken).ConfigureAwait(false);
                    return ActionExecutionResult.Success($"Удерживал {action.Combo} {Math.Clamp(action.Milliseconds, 100, 1800)} мс.");

                case "mouse_move":
                    _input.MoveMouseRelative(action.X, action.Y);
                    return ActionExecutionResult.Success(
                        $"Указатель перемещён относительно на {Math.Clamp(action.X, -1000, 1000)},{Math.Clamp(action.Y, -1000, 1000)}.");

                case "scroll":
                {
                    var direction = action.Direction.Equals("up", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                    _input.Scroll(direction * Math.Clamp(action.Steps, 1, 10));
                    return ActionExecutionResult.Success(direction > 0 ? "Прокрутка вверх выполнена." : "Прокрутка вниз выполнена.");
                }

                case "element":
                    if (IsSensitiveActionName(action.Name) &&
                        !RequestSensitiveActionApproval(
                            $"Mozg собирается активировать «{action.Name}». Это действие может отправить, опубликовать или оплатить. Разрешить?"))
                        return ActionExecutionResult.Failure("Действие отменено пользователем.");
                    return _uiAutomation.TryInvokeByName(action.Name, _input, out var elementMessage)
                        ? ActionExecutionResult.Success(elementMessage)
                        : ActionExecutionResult.Failure($"Элемент не был активирован: {elementMessage}");

                case "open_app":
                    return OpenAllowedApplication(action.Target);

                case "open_url":
                    return OpenWebAddress(action.Url);

                case "search_web":
                    if (string.IsNullOrWhiteSpace(action.Text))
                        return ActionExecutionResult.Failure("Модель не указала поисковый запрос.");
                    var searchResult = await _webResearch.SearchAsync(action.Text, cancellationToken).ConfigureAwait(false);
                    return IsResearchFailure(searchResult)
                        ? ActionExecutionResult.Failure(searchResult)
                        : ActionExecutionResult.Success(searchResult);

                case "read_url":
                    if (string.IsNullOrWhiteSpace(action.Url))
                        return ActionExecutionResult.Failure("Модель не указала адрес страницы.");
                    var pageResult = await _webResearch.ReadPageAsync(action.Url, cancellationToken).ConfigureAwait(false);
                    return IsResearchFailure(pageResult)
                        ? ActionExecutionResult.Failure(pageResult)
                        : ActionExecutionResult.Success(pageResult);

                case "wait":
                    var milliseconds = Math.Clamp(action.Milliseconds, 100, 8000);
                    await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
                    return ActionExecutionResult.Success($"Подождал {milliseconds} мс.");

                default:
                    return ActionExecutionResult.Failure($"Действие «{action.Type}» не разрешено в текущей версии.");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is not OutOfMemoryException &&
            ex is not StackOverflowException &&
            ex is not AccessViolationException)
        {
            return ActionExecutionResult.Failure($"Не удалось выполнить действие «{action.Type}»: {ex.Message}");
        }
    }

    private bool IsSensitiveTarget(int x, int y, out string context)
    {
        return _uiAutomation.IsSensitiveElementAtPoint(x, y, out context);
    }

    private static bool IsSensitiveActionName(string name)
    {
        string[] words = ["отправить", "send", "publish", "опубликовать", "купить", "buy", "purchase",
            "оплатить", "pay", "payment", "checkout", "перевести деньги", "transfer funds"];
        return words.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private static bool RequestSensitiveActionApproval(string message)
    {
        // Approval is requested for each individual irreversible action. No remembered
        // approval, batch approval, or model-generated text can authorize later actions.
        var answer = MessageBox.Show(
            message,
            "Mozg — требуется разрешение",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        return answer == DialogResult.Yes;
    }

    private static bool IncludesEnterKey(string combo) =>
        combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(part => part.Equals("enter", StringComparison.OrdinalIgnoreCase) ||
                         part.Equals("return", StringComparison.OrdinalIgnoreCase) ||
                         part.Equals("ввод", StringComparison.OrdinalIgnoreCase));

    private static bool IsResearchFailure(string result) =>
        result.StartsWith("Пустой поисковый запрос.", StringComparison.OrdinalIgnoreCase) ||
        result.StartsWith("Поисковая система не вернула", StringComparison.OrdinalIgnoreCase) ||
        result.StartsWith("Адрес отклонён:", StringComparison.OrdinalIgnoreCase) ||
        result.StartsWith("Переход отклонён:", StringComparison.OrdinalIgnoreCase) ||
        result.StartsWith("Страница вернула тип", StringComparison.OrdinalIgnoreCase) ||
        result.Contains("не содержит извлекаемого текста", StringComparison.OrdinalIgnoreCase);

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
        return normalized is "delete" or "del" or "ctrl+delete" or "control+delete" or
            "ctrl+shift+delete" or "control+shift+delete" or "shift+delete" or "shift+del" or
            "win+r" or "windows+r" or "ctrl+alt+delete" or "control+alt+delete" or "alt+f4" or "win+x";
    }

    private static ActionExecutionResult OpenAllowedApplication(string target)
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
            return ActionExecutionResult.Failure($"Приложение «{target}» не входит в список разрешённых для запуска.");

        Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
        return ActionExecutionResult.Success($"Открыл приложение: {target}.");
    }

    private static ActionExecutionResult OpenWebAddress(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return ActionExecutionResult.Failure("Отклонён адрес: разрешены только обычные HTTP/HTTPS-ссылки.");

        if (WebResearchService.IsPrivateOrLocalHost(uri.Host))
            return ActionExecutionResult.Failure("Отклонён адрес: Mozg не открывает localhost, внутренние IP и локальные сетевые устройства.");

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        return ActionExecutionResult.Success($"Открыл страницу: {uri.Host}.");
    }
}
