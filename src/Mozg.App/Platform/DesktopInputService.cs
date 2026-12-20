using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Mozg.Platform;

public sealed class DesktopInputService
{
    private static readonly Dictionary<string, Keys> KeyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = Keys.Enter, ["ввод"] = Keys.Enter, ["return"] = Keys.Enter,
        ["tab"] = Keys.Tab, ["таб"] = Keys.Tab, ["esc"] = Keys.Escape, ["escape"] = Keys.Escape,
        ["пробел"] = Keys.Space, ["space"] = Keys.Space, ["backspace"] = Keys.Back,
        ["delete"] = Keys.Delete, ["del"] = Keys.Delete, ["вверх"] = Keys.Up, ["up"] = Keys.Up,
        ["вниз"] = Keys.Down, ["down"] = Keys.Down, ["влево"] = Keys.Left, ["left"] = Keys.Left,
        ["вправо"] = Keys.Right, ["right"] = Keys.Right, ["home"] = Keys.Home, ["end"] = Keys.End,
        ["pageup"] = Keys.PageUp, ["pagedown"] = Keys.PageDown, ["shift"] = Keys.ShiftKey,
        ["ctrl"] = Keys.ControlKey, ["control"] = Keys.ControlKey, ["alt"] = Keys.Menu,
        ["win"] = Keys.LWin, ["windows"] = Keys.LWin,
        ["f1"] = Keys.F1, ["f2"] = Keys.F2, ["f3"] = Keys.F3, ["f4"] = Keys.F4,
        ["f5"] = Keys.F5, ["f6"] = Keys.F6, ["f7"] = Keys.F7, ["f8"] = Keys.F8,
        ["f9"] = Keys.F9, ["f10"] = Keys.F10, ["f11"] = Keys.F11, ["f12"] = Keys.F12
    };

    public void MoveCursor(int x, int y)
    {
        var bounds = SystemInformation.VirtualScreen;
        if (!bounds.Contains(x, y))
            throw new ArgumentOutOfRangeException(nameof(x), $"Координаты ({x}, {y}) находятся за пределами виртуального экрана {bounds}.");
        if (!NativeMethods.SetCursorPos(x, y))
            throw new InvalidOperationException("Windows не разрешила переместить курсор.");
    }

    public void Click(int x, int y, string button = "left", int count = 1)
    {
        MoveCursor(x, y);
        var (down, up) = button.ToLowerInvariant() switch
        {
            "right" or "правая" => (NativeMethods.MOUSEEVENTF_RIGHTDOWN, NativeMethods.MOUSEEVENTF_RIGHTUP),
            "middle" or "средняя" => (NativeMethods.MOUSEEVENTF_MIDDLEDOWN, NativeMethods.MOUSEEVENTF_MIDDLEUP),
            _ => (NativeMethods.MOUSEEVENTF_LEFTDOWN, NativeMethods.MOUSEEVENTF_LEFTUP)
        };

        for (var i = 0; i < Math.Clamp(count, 1, 2); i++)
        {
            SendMouse(down);
            SendMouse(up);
            Thread.Sleep(65);
        }
    }

    public void MoveMouseRelative(int deltaX, int deltaY)
    {
        var dx = Math.Clamp(deltaX, -1000, 1000);
        var dy = Math.Clamp(deltaY, -1000, 1000);
        if (dx == 0 && dy == 0) return;

        var input = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_MOUSE,
            U = new NativeMethods.InputUnion
            {
                mi = new NativeMethods.MOUSEINPUT { dx = dx, dy = dy, dwFlags = NativeMethods.MOUSEEVENTF_MOVE }
            }
        };
        Send(new[] { input });
    }

    public async Task HoldKeyComboAsync(string combo, int durationMilliseconds, CancellationToken cancellationToken = default)
    {
        var names = combo.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (names.Length == 0 || names.Length > 4)
            throw new ArgumentException("Укажи комбинацию из 1–4 клавиш.");

        var keys = names.Select(ParseKey).ToArray();
        if (keys.Any(key => key is Keys.LWin or Keys.RWin or Keys.Delete or Keys.Escape or Keys.Menu))
            throw new ArgumentException("Эта клавиша запрещена в режиме удержания.");

        var down = keys.Select(key => KeyInput((ushort)key, keyUp: false)).ToArray();
        var up = keys.Reverse().Select(key => KeyInput((ushort)key, keyUp: true)).ToArray();
        Send(down);
        try
        {
            await Task.Delay(Math.Clamp(durationMilliseconds, 100, 1800), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Send(up);
        }
    }

    public void Scroll(int notches)
    {
        var bounded = Math.Clamp(notches, -20, 20);
        var input = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_MOUSE,
            U = new NativeMethods.InputUnion
            {
                mi = new NativeMethods.MOUSEINPUT
                {
                    mouseData = unchecked((uint)(bounded * 120)),
                    dwFlags = NativeMethods.MOUSEEVENTF_WHEEL
                }
            }
        };
        Send(new[] { input });
    }

    public void TypeText(string text)
    {
        if (text.Length > 20_000)
            throw new ArgumentException("Одна команда ограничена 20 000 символами.");

        foreach (var character in text)
        {
            var down = new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_KEYBOARD,
                U = new NativeMethods.InputUnion
                {
                    ki = new NativeMethods.KEYBDINPUT { wScan = character, dwFlags = NativeMethods.KEYEVENTF_UNICODE }
                }
            };
            var up = new NativeMethods.INPUT
            {
                type = NativeMethods.INPUT_KEYBOARD,
                U = new NativeMethods.InputUnion
                {
                    ki = new NativeMethods.KEYBDINPUT { wScan = character, dwFlags = NativeMethods.KEYEVENTF_UNICODE | NativeMethods.KEYEVENTF_KEYUP }
                }
            };
            Send(new[] { down, up });
        }
    }

    public void PressKeyCombo(string combo)
    {
        var names = combo.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (names.Length == 0 || names.Length > 4)
            throw new ArgumentException("Укажи комбинацию из 1–4 клавиш, например ctrl+l.");

        var keys = names.Select(ParseKey).ToArray();
        var inputs = new List<NativeMethods.INPUT>();
        foreach (var key in keys)
            inputs.Add(KeyInput((ushort)key, keyUp: false));
        foreach (var key in keys.Reverse())
            inputs.Add(KeyInput((ushort)key, keyUp: true));
        Send(inputs.ToArray());
    }

    private static Keys ParseKey(string name)
    {
        if (KeyAliases.TryGetValue(name, out var alias)) return alias;
        if (Enum.TryParse<Keys>(name, true, out var parsed)) return parsed;
        if (name.Length == 1 && char.IsLetterOrDigit(name[0]))
            return (Keys)char.ToUpperInvariant(name[0]);
        throw new ArgumentException($"Неизвестная клавиша: {name}");
    }

    private static NativeMethods.INPUT KeyInput(ushort key, bool keyUp) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = key,
                dwFlags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0
            }
        }
    };

    private static void SendMouse(uint flags)
    {
        var input = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_MOUSE,
            U = new NativeMethods.InputUnion { mi = new NativeMethods.MOUSEINPUT { dwFlags = flags } }
        };
        Send(new[] { input });
    }

    private static void Send(NativeMethods.INPUT[] inputs)
    {
        var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
        if (sent != (uint)inputs.Length)
            throw new InvalidOperationException($"Windows приняла только {sent} из {inputs.Length} событий ввода.");
    }
}
