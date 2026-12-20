using System.Diagnostics;
using System.Text.RegularExpressions;
using Mozg.Platform;

namespace Mozg.Core;

public sealed class AgentCommandProcessor
{
    private readonly ScreenCaptureService _screenCapture;
    private readonly WindowService _windows;
    private readonly UiAutomationService _uiAutomation;
    private readonly DesktopInputService _input = new();
    private readonly AgentMemoryStore _memory;

    public bool LastActionChangedScreen { get; private set; }

    public AgentCommandProcessor(ScreenCaptureService screenCapture, WindowService windows,
        UiAutomationService uiAutomation, AgentMemoryStore memory)
    {
        _screenCapture = screenCapture;
        _windows = windows;
        _uiAutomation = uiAutomation;
        _memory = memory;
    }

    public async Task<string> ExecuteAsync(string rawCommand, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LastActionChangedScreen = false;
        var command = rawCommand.Trim();
        await _memory.AppendAsync("user-command", command, cancellationToken);
        var result = ExecuteKnownCommand(command, cancellationToken);
        await _memory.AppendAsync("result", result, cancellationToken);
        return result;
    }

    private string ExecuteKnownCommand(string command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        if (Is(command, "помощь", "help", "что ты умеешь")) return HelpText();

        if (Is(command, "покажи окна", "список окон", "какие окна открыты"))
        {
            var windows = _windows.GetOpenWindows();
            return windows.Count == 0 ? "Не найдено открытых окон с заголовками."
                : string.Join(Environment.NewLine, windows.Select((w, i) => $"{i + 1}. {w.Title}"));
        }

        if (Is(command, "покажи элементы", "что на экране", "прочитай экран"))
        {
            var elements = _uiAutomation.GetVisibleElements(100);
            LastActionChangedScreen = true;
            return elements.Count == 0
                ? "Видимые подписанные элементы через Windows UI Automation не обнаружены. Снимок экрана можно получить командой «сделай скрин»."
                : string.Join(Environment.NewLine, elements.Select((x, i) =>
                    $"{i + 1}. {x.Name} [{x.ControlType}] — {x.X:0},{x.Y:0} {x.Width:0}×{x.Height:0}"));
        }

        if (Is(command, "сделай скрин", "скриншот", "снимок экрана"))
        {
            var shot = _screenCapture.Capture();
            LastActionChangedScreen = true;
            return $"Снимок экрана сохранён: {shot.FilePath} ({shot.Width}×{shot.Height}).";
        }

        var openMatch = Regex.Match(command, @"^(?:открой|запусти)\s+(.+)$", RegexOptions.IgnoreCase);
        if (openMatch.Success) return OpenAllowedTarget(openMatch.Groups[1].Value.Trim());

        var searchMatch = Regex.Match(command, @"^(?:найди в интернете|поищи в интернете)\s+(.+)$", RegexOptions.IgnoreCase);
        if (searchMatch.Success)
        {
            var query = Uri.EscapeDataString(searchMatch.Groups[1].Value.Trim());
            Process.Start(new ProcessStartInfo($"https://www.google.com/search?q={query}") { UseShellExecute = true });
            LastActionChangedScreen = true;
            return "Открыл поиск в браузере. Автоматическое чтение и проверка найденных веб-страниц будут добавлены на следующем этапе.";
        }

        var typeMatch = Regex.Match(command, @"^(?:напечатай|напиши|введи)\s+([\s\S]*)$", RegexOptions.IgnoreCase);
        if (typeMatch.Success)
        {
            _input.TypeText(typeMatch.Groups[1].Value);
            LastActionChangedScreen = true;
            return $"Отправлен текст ({typeMatch.Groups[1].Value.Length} символов) в активное окно.";
        }

        var moveMatch = Regex.Match(command, @"^(?:перемести курсор|двигай мышь)\s+(\d+)\s*[, ]\s*(\d+)$", RegexOptions.IgnoreCase);
        if (moveMatch.Success)
        {
            _input.MoveCursor(int.Parse(moveMatch.Groups[1].Value), int.Parse(moveMatch.Groups[2].Value));
            LastActionChangedScreen = true;
            return $"Курсор перемещён в точку {moveMatch.Groups[1].Value}, {moveMatch.Groups[2].Value}.";
        }

        var clickMatch = Regex.Match(command, @"^(?:(двойной)\s+)?(?:клик|кликни|нажми мышью)\s+(\d+)\s*[, ]\s*(\d+)(?:\s+(правой|левой))?$", RegexOptions.IgnoreCase);
        if (clickMatch.Success)
        {
            var button = clickMatch.Groups[4].Value.Equals("правой", StringComparison.OrdinalIgnoreCase) ? "right" : "left";
            var count = clickMatch.Groups[1].Success ? 2 : 1;
            _input.Click(int.Parse(clickMatch.Groups[2].Value), int.Parse(clickMatch.Groups[3].Value), button, count);
            LastActionChangedScreen = true;
            return $"Выполнен {(count == 2 ? "двойной " : "")}щелчок ({button}) в точке {clickMatch.Groups[2].Value}, {clickMatch.Groups[3].Value}.";
        }

        var elementMatch = Regex.Match(command, @"^(?:нажми элемент|нажми кнопку|выбери элемент)\s+(.+)$", RegexOptions.IgnoreCase);
        if (elementMatch.Success)
        {
            var ok = _uiAutomation.TryInvokeByName(elementMatch.Groups[1].Value.Trim(), _input, out var message);
            LastActionChangedScreen = ok;
            return message;
        }

        var keyMatch = Regex.Match(command, @"^(?:нажми|клавиши?)\s+([a-z0-9а-яё]+(?:\s*\+\s*[a-z0-9а-яё]+){0,3})$", RegexOptions.IgnoreCase);
        if (keyMatch.Success)
        {
            _input.PressKeyCombo(keyMatch.Groups[1].Value.Replace(" ", ""));
            LastActionChangedScreen = true;
            return $"Нажата комбинация: {keyMatch.Groups[1].Value}.";
        }

        if (command.StartsWith("прокрути", StringComparison.OrdinalIgnoreCase) ||
            command.StartsWith("скролл", StringComparison.OrdinalIgnoreCase))
        {
            var upward = command.Contains("вверх", StringComparison.OrdinalIgnoreCase);
            var match = Regex.Match(command, @"(\d+)");
            var notches = (upward ? 1 : -1) * (match.Success ? Math.Clamp(int.Parse(match.Value), 1, 5) : 4);
            _input.Scroll(notches);
            LastActionChangedScreen = true;
            return notches < 0 ? "Прокрутил вниз." : "Прокрутил вверх.";
        }

        var switchMatch = Regex.Match(command, @"^(?:переключись в окно|активируй окно)\s+(.+)$", RegexOptions.IgnoreCase);
        if (switchMatch.Success)
        {
            var ok = _windows.ActivateByTitle(switchMatch.Groups[1].Value.Trim());
            LastActionChangedScreen = ok;
            return ok ? "Окно активировано." : "Окно с таким фрагментом заголовка не найдено или Windows не разрешила переключение.";
        }

        return "Пока не понимаю эту команду. Ядро управления уже умеет выполнять базовые действия с мышью, клавиатурой, окнами и элементами интерфейса. Напиши «помощь», чтобы увидеть команды. Свободное рассуждение и самостоятельный визуальный агент ещё не подключены.";
    }

    private static string OpenAllowedTarget(string target)
    {
        var normalized = target.ToLowerInvariant();
        var executable = normalized switch
        {
            "блокнот" or "notepad" => "notepad.exe",
            "калькулятор" or "калькулятор windows" or "calculator" => "calc.exe",
            "проводник" or "проводник windows" or "explorer" => "explorer.exe",
            "диспетчер задач" or "task manager" => "taskmgr.exe",
            "paint" or "паинт" => "mspaint.exe",
            "параметры" or "настройки" => "ms-settings:",
            "браузер" or "интернет" => "https://www.google.com",
            _ => ""
        };
        if (string.IsNullOrEmpty(executable))
            return $"«{target}» пока не входит в список разрешённых приложений. Сейчас можно открыть: блокнот, калькулятор, проводник, диспетчер задач, Paint, настройки или браузер.";

        Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
        return $"Открываю: {target}.";
    }

    private static bool Is(string value, params string[] choices) =>
        choices.Any(choice => value.Equals(choice, StringComparison.OrdinalIgnoreCase));

    private static string HelpText() =>
        "Команды Mozg 0.1:\n" +
        "• открой блокнот / калькулятор / проводник / браузер / настройки\n" +
        "• напечатай любой текст\n" +
        "• нажми enter, esc, ctrl+l, alt+tab, ctrl+shift+esc\n" +
        "• перемести курсор 500 300\n" +
        "• кликни 500 300 / двойной клик 500 300\n" +
        "• нажми элемент Сохранить\n" +
        "• прокрути вниз / прокрути вверх 2\n" +
        "• переключись в окно Блокнот\n" +
        "• покажи элементы / покажи окна / сделай скрин\n" +
        "• найди в интернете запрос";
}
