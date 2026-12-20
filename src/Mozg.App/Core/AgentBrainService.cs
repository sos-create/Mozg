using System.IO;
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
        if (pending is not null &&
            !string.Equals(pending.Goal, userGoal, StringComparison.OrdinalIgnoreCase))
        {
            return $"Есть незавершённая задача: «{pending.Goal}». Сначала продолжи её кнопкой «Продолжить задачу». Новая команда не заменит сохранённую цель.";
        }

        var isResuming = pending is not null &&
            string.Equals(pending.Goal, userGoal, StringComparison.OrdinalIgnoreCase);
        var startedAt = isResuming ? pending!.StartedAt : DateTimeOffset.Now;
        var previousResult = isResuming
            ? pending!.LastActionResult
            : "Это первый шаг; действий ещё не было.";
        var successfulActionHistory = isResuming
            ? pending!.ActionHistory.ToList()
            : new List<string>();
        var hadFailedAction = isResuming && pending!.HadFailedAction;
        var firstStep = isResuming ? pending!.LastCompletedStep + 1 : 1;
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

        for (var sessionStep = 1; sessionStep <= MaximumActionsPerSession; sessionStep++)
        {
            var step = firstStep + sessionStep - 1;
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"Mozg смотрит на экран: действие {sessionStep}/{MaximumActionsPerSession}, общий шаг №{step}…");

            var capture = await Task.Run(() => _screenCapture.Capture(), cancellationToken).ConfigureAwait(false);
            if (CameraEnabled && (sessionStep == 1 || sessionStep % 3 == 0))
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

            var elements = await Task.Run(() =>
            {
                var general = _uiAutomation.GetVisibleElements(100);
                var desktopIcons = _uiAutomation.GetDesktopIcons(80);
                return general.Concat(desktopIcons)
                    .GroupBy(element => $"{element.ControlType}|{element.Name}|{element.X:0}|{element.Y:0}")
                    .Select(group => group.First())
                    .Take(180)
                    .ToArray();
            }, cancellationToken).ConfigureAwait(false);
            // UI Automation reports desktop-global coordinates. The model's clicks are
            // relative to the captured screenshot, so normalize for multi-monitor layouts
            // and displays whose virtual desktop starts at a negative X/Y coordinate.
            var screenshotElements = elements
                .Select(element => element with { X = element.X - capture.Left, Y = element.Y - capture.Top })
                .ToArray();
            var memories = await _memory.ReadContextAsync(userGoal, 10, cancellationToken).ConfigureAwait(false);

            BrainDecision decision;
            try
            {
                decision = await _brain.DecideAsync(
                    userGoal, step, sessionStep, previousResult, capture.FilePath, screenshotElements, memories,
                    relevantSkills, relevantKnowledge, cameraImagePath, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                TryDeleteCameraFrame(cameraImagePath);
                cameraImagePath = null;
            }

            if (decision.Done)
            {
                var final = string.IsNullOrWhiteSpace(decision.Say)
                    ? "Модель сообщила, что задача завершена."
                    : decision.Say.Trim();
                if (successfulActionHistory.Count > 0 && !hadFailedAction)
                {
                    await _skills.SaveSuccessfulAsync(userGoal, successfulActionHistory.TakeLast(12).ToArray(), cancellationToken).ConfigureAwait(false);
                    await _memory.AppendAsync("skill-learned", $"Сохранён проверенный навык для задачи: {userGoal}", cancellationToken).ConfigureAwait(false);
                }
                else if (hadFailedAction)
                {
                    await _memory.AppendAsync("skill-not-learned", $"Навык не добавлен: в задаче были неудачные или заблокированные действия. Цель: {userGoal}", cancellationToken).ConfigureAwait(false);
                }
                await _pendingTasks.ClearAsync(cancellationToken).ConfigureAwait(false);
                await _memory.AppendAsync("assistant", final, cancellationToken).ConfigureAwait(false);
                LastActionChangedScreen = successfulActionHistory.Count > 0;
                return final;
            }

            if (decision.Action is null)
            {
                var noAction = string.IsNullOrWhiteSpace(decision.Say)
                    ? "Модель не предложила следующее действие. Незавершённая цель сохранена."
                    : decision.Say.Trim() + Environment.NewLine + "Цель сохранена; её можно продолжить после проверки.";
                await _memory.AppendAsync("assistant", noAction, cancellationToken).ConfigureAwait(false);
                return noAction;
            }

            var action = decision.Action;
            var description = DescribeAction(action);
            progress?.Report($"Действие {sessionStep}/{MaximumActionsPerSession}: {description}");

            // Persist an intent before touching the desktop. On an unexpected shutdown,
            // the next run sees that the action result is unknown and must inspect the screen first.
            var intentResult = $"Перед завершением работы было выбрано действие «{description}», но его результат неизвестен. Сначала осмотри экран и проверь состояние; не повторяй действие вслепую.";
            await _pendingTasks.SaveAsync(new PendingAgentTask(
                userGoal, startedAt, DateTimeOffset.Now, step - 1, intentResult, successfulActionHistory.ToArray(), hadFailedAction), cancellationToken).ConfigureAwait(false);

            var execution = await _actions.ExecuteAsync(action, cancellationToken).ConfigureAwait(false);
            previousResult = execution.Message;
            // A successful click/keypress is only execution telemetry. Keeping every one
            // in conversational memory made useful dialogue disappear from the model context.
            // Failed actions remain available so the agent can learn not to repeat them blindly.
            if (!execution.Succeeded)
                await _memory.AppendAsync("action-failed",
                    $"{description} -> {previousResult}", cancellationToken).ConfigureAwait(false);

            if (execution.Succeeded)
            {
                successfulActionHistory.Add($"{description}; результат: {previousResult}");
                if (successfulActionHistory.Count > 100)
                    successfulActionHistory.RemoveAt(0);
            }
            else
            {
                hadFailedAction = true;
            }

            await _pendingTasks.SaveAsync(new PendingAgentTask(
                userGoal, startedAt, DateTimeOffset.Now, step, previousResult,
                successfulActionHistory.ToArray(), hadFailedAction), cancellationToken).ConfigureAwait(false);

            if (execution.Succeeded &&
                (action.Type.Equals("search_web", StringComparison.OrdinalIgnoreCase) ||
                 action.Type.Equals("read_url", StringComparison.OrdinalIgnoreCase)))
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

    private static void TryDeleteCameraFrame(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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
