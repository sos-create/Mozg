using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Mozg.Platform;

public sealed record DesktopDeviceProfile(
    string FormFactor,
    string Manufacturer,
    string Model,
    int PhysicalKeyboards,
    int MouseClassDevices,
    bool HasTouchpad,
    bool HasTouchscreen,
    bool HasBattery,
    int MaximumTouchPoints,
    string VirtualScreen)
{
    public string ToPromptText()
    {
        var model = string.Join(" ", new[] { Manufacturer, Model }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        return string.Join(Environment.NewLine, new[]
        {
            $"Физический тип устройства: {FormFactor}.",
            $"Модель компьютера: {(string.IsNullOrWhiteSpace(model) ? "не определена Windows" : model)}.",
            $"Обнаружено физических клавиатур: {PhysicalKeyboards}; устройств класса мыши: {MouseClassDevices}.",
            $"Тачпад: {(HasTouchpad ? "обнаружен" : "не обнаружен")}; сенсорный экран: {(HasTouchscreen ? "обнаружен" : "не обнаружен")}.",
            $"Батарея ноутбука: {(HasBattery ? "обнаружена" : "не обнаружена/не сообщает состояние")}; точек касания: {MaximumTouchPoints}.",
            $"Виртуальный рабочий стол Windows: {VirtualScreen}.",
            "Ввод выполняется через системный Windows SendInput: клавиатурные события и перемещение/нажатия мыши поступают в активную Windows-сессию. Не путай тачпад ноутбука с отдельной внешней мышью."
        });
    }
}

/// <summary>
/// Detects the physical machine form factor and raw keyboard/mouse devices. This is
/// local hardware metadata; no device serial numbers or raw hardware IDs are exposed.
/// </summary>
public static class DesktopDeviceProfileService
{
    private const uint RidDeviceName = 0x20000007;
    private const uint RawMouse = 0;
    private const uint RawKeyboard = 1;
    private const uint RawHid = 2;
    private const int SmMousePresent = 19;
    private const int SmKeyboardPresent = 22;
    private const int SmTablePc = 86;
    private const int SmDigitizer = 94;
    private const int SmMaximumTouches = 95;

    public static DesktopDeviceProfile GetCurrent()
    {
        var (keyboardCount, mouseCount, hasTouchpad) = GetRawInputCounts();
        var battery = GetBatteryState();
        var manufacturer = ReadBiosValue("SystemManufacturer");
        var model = ReadBiosValue("SystemProductName");
        var family = ReadBiosValue("SystemFamily");
        var combinedModel = $"{manufacturer} {model} {family}";

        var digitizer = GetMetric(SmDigitizer);
        var hasTouchscreen = (digitizer & 0x03) != 0;
        var maximumTouches = Math.Max(0, GetMetric(SmMaximumTouches));
        var isTablet = GetMetric(SmTablePc) != 0;
        var looksLikeLaptop = ContainsLaptopHint(combinedModel);
        var formFactor = battery || looksLikeLaptop
            ? "Ноутбук"
            : isTablet
                ? "Планшет или устройство 2-в-1"
                : "Настольный ПК / рабочая станция";

        if (keyboardCount == 0 && GetMetric(SmKeyboardPresent) != 0)
            keyboardCount = 1;
        if (mouseCount == 0 && GetMetric(SmMousePresent) != 0)
            mouseCount = 1;

        var screen = SystemInformation.VirtualScreen;
        var virtualScreen = $"{screen.Width}x{screen.Height} (начало {screen.Left},{screen.Top})";

        return new DesktopDeviceProfile(
            formFactor,
            manufacturer,
            model,
            keyboardCount,
            mouseCount,
            hasTouchpad,
            hasTouchscreen,
            battery,
            maximumTouches,
            virtualScreen);
    }

    private static (int Keyboards, int Mice, bool Touchpad) GetRawInputCounts()
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            uint count = 0;
            var itemSize = (uint)Marshal.SizeOf<RawInputDeviceList>();
            var result = GetRawInputDeviceList(IntPtr.Zero, ref count, itemSize);
            if (result == uint.MaxValue || count == 0 || count > 256)
                return (0, 0, false);

            buffer = Marshal.AllocHGlobal(checked((int)(itemSize * count)));
            result = GetRawInputDeviceList(buffer, ref count, itemSize);
            if (result == uint.MaxValue)
                return (0, 0, false);

            var keyboards = 0;
            var mice = 0;
            var touchpad = false;
            for (var index = 0; index < count; index++)
            {
                var pointer = IntPtr.Add(buffer, checked((int)(index * itemSize)));
                var device = Marshal.PtrToStructure<RawInputDeviceList>(pointer);
                if (device.Type == RawKeyboard)
                    keyboards++;
                else if (device.Type == RawMouse)
                    mice++;

                if (device.Type is RawMouse or RawHid)
                {
                    var name = ReadDeviceName(device.Handle);
                    if (LooksLikeTouchpad(name))
                        touchpad = true;
                }
            }

            return (keyboards, mice, touchpad);
        }
        catch (DllNotFoundException)
        {
            return (0, 0, false);
        }
        catch (EntryPointNotFoundException)
        {
            return (0, 0, false);
        }
        catch (ExternalException)
        {
            return (0, 0, false);
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
        }
    }

    private static string ReadDeviceName(IntPtr deviceHandle)
    {
        uint characters = 0;
        var sizeResult = GetRawInputDeviceInfo(deviceHandle, RidDeviceName, IntPtr.Zero, ref characters);
        if (sizeResult == uint.MaxValue || characters == 0 || characters > 2_048)
            return string.Empty;

        var text = new StringBuilder((int)characters + 1);
        var result = GetRawInputDeviceInfoString(deviceHandle, RidDeviceName, text, ref characters);
        return result == uint.MaxValue ? string.Empty : text.ToString();
    }

    private static bool LooksLikeTouchpad(string deviceName) =>
        deviceName.Contains("touchpad", StringComparison.OrdinalIgnoreCase) ||
        deviceName.Contains("trackpad", StringComparison.OrdinalIgnoreCase) ||
        deviceName.Contains("i2c", StringComparison.OrdinalIgnoreCase) ||
        deviceName.Contains("elan", StringComparison.OrdinalIgnoreCase) ||
        deviceName.Contains("syna", StringComparison.OrdinalIgnoreCase) ||
        deviceName.Contains("synaptics", StringComparison.OrdinalIgnoreCase) ||
        deviceName.Contains("etd", StringComparison.OrdinalIgnoreCase);

    private static bool GetBatteryState()
    {
        if (!GetSystemPowerStatus(out var status))
            return false;

        return status.BatteryFlag != 128 &&
               status.BatteryFlag != 255 &&
               (status.BatteryLifePercent <= 100 || status.BatteryFlag is 1 or 2 or 4 or 8);
    }

    private static string ReadBiosValue(string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return key?.GetValue(name)?.ToString()?.Trim() ?? string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
        catch (System.Security.SecurityException)
        {
            return string.Empty;
        }
    }

    private static bool ContainsLaptopHint(string model)
    {
        string[] hints =
        [
            "laptop", "notebook", "portable", "ultrabook", "chromebook", "thinkpad",
            "vivobook", "zenbook", "ideapad", "latitude", "inspiron", "pavilion",
            "spectre", "surface pro", "surface laptop", "macbook", "travelmate",
            "aspire", "swift notebook"
        ];
        return hints.Any(hint => model.Contains(hint, StringComparison.OrdinalIgnoreCase));
    }

    private static int GetMetric(int index)
    {
        try { return GetSystemMetrics(index); }
        catch (EntryPointNotFoundException) { return 0; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDeviceList
    {
        public IntPtr Handle;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(IntPtr devices, ref uint count, uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoString(IntPtr device, uint command, StringBuilder data, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
