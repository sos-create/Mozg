using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Windows.Forms;

namespace Mozg.Platform;

public sealed record RuntimeTuning(
    string ProfileName,
    int Threads,
    int ContextSize,
    int BatchSize,
    int MicroBatchSize,
    int ImageMaxTokens,
    bool TryVulkan,
    bool UseQ4Model,
    bool OnBattery);

public sealed record VideoAdapterInfo(string Name, ulong DedicatedMemoryBytes);

public sealed record HardwareProfile(
    string ProcessorName,
    int LogicalProcessors,
    ulong TotalMemoryBytes,
    ulong AvailableMemoryBytes,
    VideoAdapterInfo? DiscreteAdapter,
    bool OnBattery,
    RuntimeTuning Tuning)
{
    public double TotalMemoryGb => TotalMemoryBytes / 1_000_000_000d;
    public double DedicatedVideoMemoryGb => (DiscreteAdapter?.DedicatedMemoryBytes ?? 0) / 1_000_000_000d;
    public string UserSummary =>
        $"{ProcessorName}; {LogicalProcessors} логических процессора; {TotalMemoryGb:0.#} ГБ RAM; " +
        $"{(DiscreteAdapter is null ? "дискретная видеокарта не обнаружена" : $"{DiscreteAdapter.Name}, {DedicatedVideoMemoryGb:0.#} ГБ VRAM")}; " +
        $"{(OnBattery ? "работа от батареи" : "питание от сети/не определено")}; профиль: {Tuning.ProfileName}; " +
        $"модель: {(Tuning.UseQ4Model ? "Q4_K_M" : "Q8_0")}, потоков: {Tuning.Threads}, контекст: {Tuning.ContextSize}.";
}

public sealed class HardwareProfileService
{
    private const ulong Gb = 1_000_000_000UL;

    public HardwareProfile Current { get; }

    public HardwareProfileService() => Current = Detect();

    private static HardwareProfile Detect()
    {
        var processor = ReadProcessorName();
        var logicalProcessors = Math.Max(1, Environment.ProcessorCount);
        var memory = ReadMemoryStatus();
        var totalMemory = memory.TotalPhysical > 0
            ? memory.TotalPhysical
            : (ulong)Math.Max(1, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        var availableMemory = memory.AvailablePhysical;
        var adapter = FindDiscreteAdapter();
        var onBattery = ReadBatteryState();
        var hasDiscreteGpu = adapter is { DedicatedMemoryBytes: >= 3_000_000_000UL };
        var enoughVramForQ8 = adapter is { DedicatedMemoryBytes: >= 6_000_000_000UL };

        var economy = logicalProcessors <= 4 || totalMemory < 12 * Gb;
        var performance = logicalProcessors >= 12 && totalMemory >= 24 * Gb;
        var profileName = economy ? "экономичный" : performance ? "производительный" : "сбалансированный";

        // Small CPU-only devices use Q4. Q8 is reserved for a discrete GPU with
        // at least 6 GB dedicated VRAM, sufficient system RAM and AC power.
        var tryVulkan = hasDiscreteGpu && !onBattery;
        var useQ4 = !tryVulkan || !enoughVramForQ8 || totalMemory < 16 * Gb;

        int threads;
        int context;
        int batch;
        int microBatch;
        int imageTokens;

        if (economy)
        {
            threads = logicalProcessors <= 2 ? 2 : 3;
            context = totalMemory < 10 * Gb ? 2048 : 4096;
            batch = 128;
            microBatch = 64;
            imageTokens = 512;
        }
        else if (performance)
        {
            threads = Math.Clamp(logicalProcessors - 2, 4, 8);
            context = 8192;
            batch = 512;
            microBatch = 128;
            imageTokens = 1024;
        }
        else
        {
            threads = Math.Clamp(logicalProcessors - 1, 2, 6);
            context = totalMemory >= 24 * Gb ? 8192 : 4096;
            batch = 256;
            microBatch = 128;
            imageTokens = 768;
        }

        if (onBattery)
            threads = Math.Max(2, threads - 1);

        if (availableMemory > 0 && availableMemory < 3 * Gb)
        {
            context = Math.Min(context, 2048);
            batch = Math.Min(batch, 64);
            microBatch = Math.Min(microBatch, 32);
            imageTokens = Math.Min(imageTokens, 384);
            threads = Math.Min(threads, 2);
        }

        var tuning = new RuntimeTuning(profileName, threads, context, batch, microBatch,
            imageTokens, tryVulkan, useQ4, onBattery);

        return new HardwareProfile(processor, logicalProcessors, totalMemory, availableMemory,
            adapter, onBattery, tuning);
    }

    private static string ReadProcessorName()
    {
        try
        {
            return Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                "ProcessorNameString",
                null)?.ToString()?.Trim() ?? "Неизвестный процессор";
        }
        catch (UnauthorizedAccessException) { return "Неизвестный процессор"; }
        catch (System.Security.SecurityException) { return "Неизвестный процессор"; }
    }

    private static (ulong TotalPhysical, ulong AvailablePhysical) ReadMemoryStatus()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        try
        {
            return GlobalMemoryStatusEx(ref status)
                ? (status.TotalPhysical, status.AvailablePhysical)
                : (0, 0);
        }
        catch (DllNotFoundException) { return (0, 0); }
        catch (EntryPointNotFoundException) { return (0, 0); }
    }

    private static bool ReadBatteryState()
    {
        try { return SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; }
        catch { return false; }
    }

    private static VideoAdapterInfo? FindDiscreteAdapter()
    {
        const string videoClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(videoClass);
            if (root is null) return null;

            var adapters = new List<VideoAdapterInfo>();
            foreach (var childName in root.GetSubKeyNames().Where(name =>
                         name.Length == 4 && name.All(char.IsDigit)))
            {
                using var child = root.OpenSubKey(childName);
                if (child is null) continue;

                var name = child.GetValue("DriverDesc")?.ToString()
                    ?? child.GetValue("HardwareInformation.AdapterString")?.ToString()
                    ?? "";
                if (string.IsNullOrWhiteSpace(name) ||
                    name.Contains("Microsoft Basic Display", StringComparison.OrdinalIgnoreCase))
                    continue;

                var memory = ReadAdapterMemory(child.GetValue("HardwareInformation.qwMemorySize"))
                    ?? ReadAdapterMemory(child.GetValue("HardwareInformation.MemorySize"))
                    ?? 0UL;

                var looksDiscrete = name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("Radeon PRO", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("Arc A", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("Arc B", StringComparison.OrdinalIgnoreCase);
                if (memory < 3 * Gb && !looksDiscrete) continue;
                if (memory == 0 && looksDiscrete) memory = 4 * Gb;
                adapters.Add(new VideoAdapterInfo(name.Trim(), memory));
            }

            return adapters.OrderByDescending(x => x.DedicatedMemoryBytes).FirstOrDefault();
        }
        catch (UnauthorizedAccessException) { return null; }
        catch (System.Security.SecurityException) { return null; }
    }

    private static ulong? ReadAdapterMemory(object? value)
    {
        return value switch
        {
            ulong unsigned => unsigned,
            long signed when signed > 0 => (ulong)signed,
            uint unsigned32 => unsigned32,
            int signed32 when signed32 > 0 => (ulong)signed32,
            byte[] bytes when bytes.Length >= 8 => BitConverter.ToUInt64(bytes, 0),
            byte[] bytes when bytes.Length >= 4 => BitConverter.ToUInt32(bytes, 0),
            string text when ulong.TryParse(text, out var parsed) => parsed,
            _ => null
        };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
