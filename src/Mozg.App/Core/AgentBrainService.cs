using Mozg.Platform;

namespace Mozg.Core;

public sealed class AgentBrainService
{
    private readonly LocalBrainClient _brain;
    private readonly ScreenCaptureService _screenCapture;
    private readonly UiAutomationService _uiAutomation;
    private readonly BrainActionExecutor _actions;
    private readonly AgentMemoryStore _memory;
    private readonly SkillStore _skills;
    private readonly CameraCaptureService _camera;
    private readonly KnowledgeStore _knowledge;
    private readonly PendingTaskStore _pendingTasks;
    private const int MaximumActionsPerSession = 24;

    public bool CameraEnabled { get; set; }
    public bool LastActionChangedScreen { get; private set; }

    public AgentBrainService(LocalBrainClient brain, ScreenCaptureService screenCapture,
        UiAutomationService uiAutomation, BrainActionExecutor actions, AgentMemoryStore memory,
        SkillStore skills, CameraCaptureService camera, KnowledgeStore knowledge, PendingTaskStore pendingTasks)
    {
        _brain = brain;
        _screenCapture = screenCapture;
        _uiAutomation = uiAutomation;
        _actions = actions;
        _memory = memory;
        _skills = skills;
        _camera = camera;
        _knowledge = knowledge;
        _pendingTasks = pendingTasks;
    }

    public async Task<string> RunTaskAsync(
        string userGoal,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        LastActionChangedScreen = false;
        await _memory.AppendAsync("user", userGoal, cancellationToken).ConfigureAwait(false);

        var pending = await _pendingTasks.LoadAsync(cancellationToken).ConfigureAwait(false);
        var isResuming = pending is not null &&
            string.Equals(pending.Goal, userGoal, StringComparison.OrdinalIgnoreCase);
        var startedAt = isResuming ? pending!.StartedAt : DateTimeOffset.Now;
        var previousResult = isResuming
            ? pending!.LastActionResult
            : "Это первый шаг; действий ещё не было.";
        var successfulActionHistory = isResuming
            ? pending!.ActionHistory.ToList()
            : new List<string>();
        var firstStep = isResuming ? Math.Clamp(pending!.LastCompletedStep + 1, 1, MaximumActionsPerSession) : 1;
        string? cameraImagePath = null;

        var relevantSkills = await _skills.FindRelevantAsync(userGoal, 3, cancellationToken).ConfigureAwait(false);
        var relevantKnowledge = await _knowledge.FindRelevantAsync(userGoal, 4, 8000, cancellationToken).ConfigureAwait(false);
        if (relevantSkills.Count > 0 || relevantKnowledge.Count > 0)
            progress?.Report($"Использую память: навыков — {relevantSkills.Count}, источников знаний — {relevantKnowledge.Count}.");

        if (!isResuming)
        {
            await _pendingTasks.SaveAsync(new PendingAgentTask(
                userGoal, startedAt, DateTimeOffset.Now, 0, previousResult, successfulActionHistory), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            progress?.Report("Продолжаю незавершённую задачу после предыдущего запуска…");
        }

        for (var step = firstStep; step <= MaximumActionsPerSession; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"Mozg смотрит на экран и планирует действие {step}/{MaximumActionsPerSession}…");

            var capture = await Task.Run(() => _screenCapture.Capture(), cancellationToken).ConfigureAwait(false);
            if (CameraEnabled && (step == 1 || step % 3 == 0))
            {
                try
                {
                    progress?.Report("Получаю кадр с камеры…");
                    cameraImagePath = await _camera.CaptureFirstCameraAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    cameraImagePath = null;
                    previousResult = $"Камера сейчас недоступна: {ex.Message}";
                }
            }

            var elements = await Task.Run(() => _uiAutomation.GetVisibleElements(100), cancellationToken).ConfigureAwait(false);
            var memories = await _memory.ReadRecentAsync(10, cancellationToken).ConfigureAwait(false);

            var decision = await _brain.DecideAsync(
                userGoal, step, previousResult, capture.FilePath, elements, memories, relevantSkills, relevantKnowledge, cameraImagePath, cancellationToken).ConfigureAwait(false);

            if (decision.Done || decision.Action is null)
            {
                var final = string.IsNullOrWhiteSpace(decision.Say)
                    ? "Модель завершила задачу, новых действий не предложено."
                    : decision.Say.Trim();
                if (step > 1 && successfulActionHistory.Count > 0 && decision.Done)
                {
                    await _skills.SaveSuccessfulAsync(userGoal, successfulActionHistory, cancellationToken).ConfigureAwait(false);
                    await _memory.AppendAsync("skill-learned", $"Сохранён успешный навык для задачи: {userGoal}", cancellationToken).ConfigureAwait(false);
                }
                await _pendingTasks.ClearAsync(cancellationToken).ConfigureAwait(false);
                await _memory.AppendAsync("assistant", final, cancellationToken).ConfigureAwait(false);
                LastActionChangedScreen = step > 1;
                return final;
            }

            var action = decision.Action;
            progress?.Report($"Шаг {step}/8: {DescribeAction(action)}");
            previousResult = await _actions.ExecuteAsync(action, cancellationToken).ConfigureAwait(false);
            await _memory.AppendAsync("action", $"{DescribeAction(action)} -> {previousResult}", cancellationToken).ConfigureAwait(false);
            successfulActionHistory.Add($"{DescribeAction(action)}; результат: {previousResult}");
            await _pendingTasks.SaveAsync(new PendingAgentTask(
                userGoal, startedAt, DateTimeOffset.Now, step, previousResult, successfulActionHistory.ToArray()), cancellationToken).ConfigureAwait(false);

            if (action.Type.Equals("search_web", StringComparison.OrdinalIgnoreCase) ||
                action.Type.Equals("read_url", StringComparison.OrdinalIgnoreCase))
            {
                var source = action.Type.Equals("read_url", StringComparison.OrdinalIgnoreCase)
                    ? action.Url
                    : $"Поиск в интернете: {action.Text}";
                await _knowledge.SaveAsync(userGoal, source, previousResult, cancellationToken).ConfigureAwait(false);
            }
            LastActionChangedScreen = true;

            if (!string.IsNullOrWhiteSpace(decision.Say))
                progress?.Report(decision.Say.Trim());

            await Task.Delay(action.Type.Equals("wait", StringComparison.OrdinalIgnoreCase) ? 200 : 650, cancellationToken).ConfigureAwait(false);
        }

        const string limitMessage = "Я выполнил до 24 последовательных шагов и сохранил незавершённую задачу. Её можно продолжить после проверки результата.";
        await _memory.AppendAsync("assistant", limitMessage, cancellationToken).ConfigureAwait(false);
        return limitMessage;
    }

    private static string DescribeAction(BrainAction action) => action.Type.ToLowerInvariant() switch
    {
        "click" or "double_click" => $"нажимаю мышью {action.X},{action.Y}",
        "hold_keys" => $"удерживаю {action.Combo} {action.Milliseconds} мс",
        "mouse_move" => $"двигаю мышь относительно на {action.X},{action.Y}",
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
