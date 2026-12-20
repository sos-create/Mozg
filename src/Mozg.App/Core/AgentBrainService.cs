using Mozg.Platform;

namespace Mozg.Core;

public sealed class AgentBrainService
{
    private readonly LocalBrainClient _brain;
    private readonly ScreenCaptureService _screenCapture;
    private readonly UiAutomationService _uiAutomation;
    private readonly BrainActionExecutor _actions;
    private readonly AgentMemoryStore _memory;

    public bool LastActionChangedScreen { get; private set; }

    public AgentBrainService(LocalBrainClient brain, ScreenCaptureService screenCapture,
        UiAutomationService uiAutomation, BrainActionExecutor actions, AgentMemoryStore memory)
    {
        _brain = brain;
        _screenCapture = screenCapture;
        _uiAutomation = uiAutomation;
        _actions = actions;
        _memory = memory;
    }

    public async Task<string> RunTaskAsync(
        string userGoal,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        LastActionChangedScreen = false;
        await _memory.AppendAsync("user", userGoal, cancellationToken).ConfigureAwait(false);

        var previousResult = "Это первый шаг; действий ещё не было.";
        var transcript = new List<string>();

        for (var step = 1; step <= 8; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"Mozg смотрит на экран и планирует действие {step}/8…");

            var capture = await Task.Run(() => _screenCapture.Capture(), cancellationToken).ConfigureAwait(false);
            var elements = await Task.Run(() => _uiAutomation.GetVisibleElements(100), cancellationToken).ConfigureAwait(false);
            var memories = await _memory.ReadRecentAsync(10, cancellationToken).ConfigureAwait(false);

            var decision = await _brain.DecideAsync(
                userGoal, step, previousResult, capture.FilePath, elements, memories, cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(decision.Say))
                transcript.Add(decision.Say.Trim());

            if (decision.Done || decision.Action is null)
            {
                var final = string.IsNullOrWhiteSpace(decision.Say)
                    ? "Модель завершила задачу, новых действий не предложено."
                    : decision.Say.Trim();
                await _memory.AppendAsync("assistant", final, cancellationToken).ConfigureAwait(false);
                LastActionChangedScreen = step > 1;
                return final;
            }

            var action = decision.Action;
            progress?.Report($"Шаг {step}/8: {DescribeAction(action)}");
            previousResult = await _actions.ExecuteAsync(action, cancellationToken).ConfigureAwait(false);
            await _memory.AppendAsync("action", $"{DescribeAction(action)} -> {previousResult}", cancellationToken).ConfigureAwait(false);
            LastActionChangedScreen = true;

            if (!string.IsNullOrWhiteSpace(decision.Say))
                progress?.Report(decision.Say.Trim());

            await Task.Delay(action.Type.Equals("wait", StringComparison.OrdinalIgnoreCase) ? 200 : 650, cancellationToken).ConfigureAwait(false);
        }

        const string limitMessage = "Я выполнил до 8 последовательных шагов и остановился, чтобы проверить результат вместе с тобой. Можно дать следующую команду для продолжения.";
        await _memory.AppendAsync("assistant", limitMessage, cancellationToken).ConfigureAwait(false);
        return limitMessage;
    }

    private static string DescribeAction(BrainAction action) => action.Type.ToLowerInvariant() switch
    {
        "click" or "double_click" => $"нажимаю мышью {action.X},{action.Y}",
        "type" => $"печатаю текст ({action.Text.Length} символов)",
        "key" => $"нажимаю {action.Combo}",
        "scroll" => $"прокручиваю {action.Direction}",
        "element" => $"активирую элемент «{action.Name}»",
        "open_app" => $"открываю «{action.Target}»",
        "open_url" => $"открываю сайт {action.Url}",
        "search_web" => $"ищу в интернете «{action.Text}»",
        "wait" => $"жду {action.Milliseconds} мс",
        _ => $"выполняю {action.Type}"
    };
}
