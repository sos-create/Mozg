using System.Windows.Automation;

namespace Mozg.Platform;

public sealed record UiElementInfo(string Name, string ControlType, string AutomationId, double X, double Y, double Width, double Height);

public sealed class UiAutomationService
{
    public IReadOnlyList<UiElementInfo> GetVisibleElements(int maximum = 100)
    {
        var results = new List<UiElementInfo>();
        var root = AutomationElement.RootElement;
        var walker = TreeWalker.ControlViewWalker;
        var stack = new Stack<AutomationElement>();

        try
        {
            var first = walker.GetFirstChild(root);
            if (first is not null) stack.Push(first);

            var visited = 0;
            while (stack.Count > 0 && results.Count < maximum && visited < 3000)
            {
                var current = stack.Pop();
                visited++;
                try
                {
                    var info = current.Current;
                    var bounds = info.BoundingRectangle;
                    if (!info.IsOffscreen && !string.IsNullOrWhiteSpace(info.Name) &&
                        !bounds.IsEmpty && bounds.Width > 1 && bounds.Height > 1)
                    {
                        results.Add(new UiElementInfo(info.Name,
                            info.ControlType?.ProgrammaticName ?? "Unknown",
                            info.AutomationId ?? "", bounds.X, bounds.Y,
                            bounds.Width, bounds.Height));
                    }

                    var child = walker.GetFirstChild(current);
                    if (child is not null)
                    {
                        var siblings = new List<AutomationElement>();
                        for (var node = child; node is not null && siblings.Count < 500; node = walker.GetNextSibling(node))
                            siblings.Add(node);
                        for (var i = siblings.Count - 1; i >= 0; i--)
                            stack.Push(siblings[i]);
                    }
                }
                catch (ElementNotAvailableException) { }
                catch (InvalidOperationException) { }
            }
        }
        catch (ElementNotAvailableException) { }

        return results;
    }



    // Desktop shortcut names are exposed by Explorer's desktop ListView. Keep this
    // separate from the general UI tree so ordinary windows cannot crowd them out.
    public IReadOnlyList<UiElementInfo> GetDesktopIcons(int maximum = 80)
    {
        var icons = new List<UiElementInfo>();
        try
        {
            var topLevel = AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition);
            foreach (AutomationElement window in topLevel)
            {
                if (icons.Count >= maximum) break;
                string className;
                try { className = window.Current.ClassName ?? ""; }
                catch (ElementNotAvailableException) { continue; }

                if (!className.Equals("Progman", StringComparison.OrdinalIgnoreCase) &&
                    !className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase))
                    continue;

                var listItems = window.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                foreach (AutomationElement item in listItems)
                {
                    if (icons.Count >= maximum) break;
                    try
                    {
                        var info = item.Current;
                        var bounds = info.BoundingRectangle;
                        if (info.IsOffscreen || string.IsNullOrWhiteSpace(info.Name) ||
                            bounds.IsEmpty || bounds.Width < 8 || bounds.Height < 8)
                            continue;

                        icons.Add(new UiElementInfo(
                            info.Name, "DesktopIcon", info.AutomationId ?? "",
                            bounds.X, bounds.Y, bounds.Width, bounds.Height));
                    }
                    catch (ElementNotAvailableException) { }
                    catch (InvalidOperationException) { }
                }
            }
        }
        catch (ElementNotAvailableException) { }
        catch (InvalidOperationException) { }
        catch (UnauthorizedAccessException) { }

        return icons;
    }

    private static string? FindSensitiveContext(AutomationElement element)
    {
        string[] sensitiveWords =
        [
            "удалить", "удаление", "delete", "remove", "оплатить", "оплата", "pay", "payment",
            "купить", "покупка", "buy", "purchase", "checkout", "заказать", "order",
            "отправить", "отправка", "send", "publish", "опубликовать", "публикация",
            "transfer", "перевести деньги", "перевод средств", "подтвердить оплату"
        ];

        var current = element;
        for (var depth = 0; current is not null && depth < 6; depth++)
        {
            try
            {
                var name = current.Current.Name ?? "";
                foreach (var word in sensitiveWords)
                {
                    if (name.Contains(word, StringComparison.OrdinalIgnoreCase))
                        return name;
                }

                current = TreeWalker.ControlViewWalker.GetParent(current);
            }
            catch (ElementNotAvailableException)
            {
                break;
            }
            catch (InvalidOperationException)
            {
                break;
            }
        }

        return null;
    }

    public bool IsSensitiveElementAtPoint(int x, int y, out string context)
    {
        context = "";
        try
        {
            var element = AutomationElement.FromPoint(new System.Windows.Point(x, y));
            var sensitive = FindSensitiveContext(element);
            if (string.IsNullOrWhiteSpace(sensitive))
                return false;

            context = sensitive;
            return true;
        }
        catch (ElementNotAvailableException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public bool IsFocusedElementSensitive(out string context)
    {
        context = "";
        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null)
                return false;

            var sensitive = FindSensitiveContext(element);
            if (string.IsNullOrWhiteSpace(sensitive))
                return false;

            context = sensitive;
            return true;
        }
        catch (ElementNotAvailableException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public bool IsFocusedPasswordField(out string name)
    {
        name = "";
        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null || !element.Current.IsPassword)
                return false;

            name = element.Current.Name ?? "поле пароля";
            return true;
        }
        catch (ElementNotAvailableException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public bool TryInvokeByName(string name, DesktopInputService input, out string message)
    {
        message = "";
        if (string.IsNullOrWhiteSpace(name))
        {
            message = "Не указано имя элемента.";
            return false;
        }

        try
        {
            var condition = new PropertyCondition(
                AutomationElement.NameProperty, name.Trim(), PropertyConditionFlags.IgnoreCase);
            var element = AutomationElement.RootElement.FindFirst(TreeScope.Descendants, condition);
            if (element is null)
            {
                message = $"Элемент «{name}» не найден через Windows UI Automation.";
                return false;
            }

            var sensitiveContext = FindSensitiveContext(element);
            if (!string.IsNullOrWhiteSpace(sensitiveContext))
            {
                message = $"Нажатие заблокировано: элемент или его окно относится к потенциально необратимому действию («{sensitiveContext}»). Выполни это действие вручную после проверки.";
                return false;
            }

            if (!element.Current.IsEnabled)
            {
                message = $"Элемент «{name}» найден, но отключён.";
                return false;
            }
            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invokeObject) &&
                invokeObject is InvokePattern invokePattern)
            {
                invokePattern.Invoke();
                message = $"Нажат элемент «{name}» через UI Automation.";
                return true;
            }
            if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selectObject) &&
                selectObject is SelectionItemPattern selectionPattern)
            {
                selectionPattern.Select();
                message = $"Выбран элемент «{name}».";
                return true;
            }

            var rect = element.Current.BoundingRectangle;
            if (!rect.IsEmpty && rect.Width > 1 && rect.Height > 1)
            {
                input.Click((int)(rect.Left + rect.Width / 2), (int)(rect.Top + rect.Height / 2));
                message = $"Элемент «{name}» найден; выполнен щелчок по его центру.";
                return true;
            }
            message = $"Элемент «{name}» найден, но Windows не предоставила способ взаимодействия.";
            return false;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or UnauthorizedAccessException)
        {
            message = $"Не удалось взаимодействовать с элементом: {ex.Message}";
            return false;
        }
    }
}
