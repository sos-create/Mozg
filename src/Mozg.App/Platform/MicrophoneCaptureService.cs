using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Mozg.Platform;

public sealed class MicrophoneCaptureService
{
    private const uint WaveMapper = 0xFFFFFFFF;
    private const ushort WaveFormatPcm = 1;
    private const uint WaveHeaderDone = 0x00000001;

    public async Task<string> RecordWavAsync(TimeSpan maximumDuration, CancellationToken cancellationToken = default)
    {
        if (maximumDuration < TimeSpan.FromSeconds(1) || maximumDuration > TimeSpan.FromSeconds(20))
            throw new ArgumentOutOfRangeException(nameof(maximumDuration), "Запись должна длиться от 1 до 20 секунд.");

        var sampleRate = 16_000;
        var format = new WaveFormatEx
        {
            FormatTag = WaveFormatPcm,
            Channels = 1,
            SamplesPerSecond = (uint)sampleRate,
            AverageBytesPerSecond = (uint)(sampleRate * 2),
            BlockAlign = 2,
            BitsPerSample = 16,
            ExtraSize = 0
        };

        IntPtr waveIn = IntPtr.Zero;
        IntPtr audioBuffer = IntPtr.Zero;
        IntPtr headerPointer = IntPtr.Zero;
        var prepared = false;

        try
        {
            var openResult = WaveInOpen(out waveIn, WaveMapper, ref format, IntPtr.Zero, UIntPtr.Zero, 0);
            if (openResult != 0)
                throw new InvalidOperationException($"Не удалось открыть микрофон Windows (waveInOpen: {openResult}). Проверь разрешение на использование микрофона.");

            var bufferLength = checked((int)(sampleRate * 2 * maximumDuration.TotalSeconds));
            audioBuffer = Marshal.AllocHGlobal(bufferLength);
            headerPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WaveHeader>());

            var header = new WaveHeader
            {
                Data = audioBuffer,
                BufferLength = (uint)bufferLength,
                BytesRecorded = 0,
                User = UIntPtr.Zero,
                Flags = 0,
                Loops = 0,
                Next = IntPtr.Zero,
                Reserved = UIntPtr.Zero
            };
            Marshal.StructureToPtr(header, headerPointer, false);

            var headerSize = (uint)Marshal.SizeOf<WaveHeader>();
            var prepareResult = WaveInPrepareHeader(waveIn, headerPointer, headerSize);
            if (prepareResult != 0)
                throw new InvalidOperationException($"Не удалось подготовить буфер микрофона (код {prepareResult}).");
            prepared = true;

            var addResult = WaveInAddBuffer(waveIn, headerPointer, headerSize);
            if (addResult != 0)
                throw new InvalidOperationException($"Не удалось подключить буфер микрофона (код {addResult}).");

            var startResult = WaveInStart(waveIn);
            if (startResult != 0)
                throw new InvalidOperationException($"Не удалось начать запись с микрофона (код {startResult}).");

            var deadline = DateTime.UtcNow + maximumDuration;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = Marshal.PtrToStructure<WaveHeader>(headerPointer);
                if ((current.Flags & WaveHeaderDone) != 0)
                    break;
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }

            var stopResult = WaveInStop(waveIn);
            if (stopResult != 0)
                throw new InvalidOperationException($"Не удалось остановить запись с микрофона (код {stopResult}).");

            var completed = Marshal.PtrToStructure<WaveHeader>(headerPointer);
            var byteCount = checked((int)Math.Min(completed.BytesRecorded, (uint)bufferLength));
            if (byteCount < sampleRate / 2)
                throw new InvalidOperationException("С микрофона получено слишком мало звука. Проверь микрофон и повтори запись.");

            var pcm = new byte[byteCount];
            Marshal.Copy(audioBuffer, pcm, 0, byteCount);

            var audioDirectory = AppPaths.EnsureDirectory("Audio");
            var wavPath = Path.Combine(audioDirectory, $"recording-{DateTime.Now:yyyyMMdd-HHmmss-fff}.wav");
            WriteWaveFile(wavPath, pcm, sampleRate, channels: 1, bitsPerSample: 16);
            return wavPath;
        }
        finally
        {
            if (waveIn != IntPtr.Zero)
            {
                WaveInReset(waveIn);
                if (prepared && headerPointer != IntPtr.Zero)
                    WaveInUnprepareHeader(waveIn, headerPointer, (uint)Marshal.SizeOf<WaveHeader>());
                WaveInClose(waveIn);
            }

            if (headerPointer != IntPtr.Zero) Marshal.FreeHGlobal(headerPointer);
            if (audioBuffer != IntPtr.Zero) Marshal.FreeHGlobal(audioBuffer);
        }
    }

    private static void WriteWaveFile(string path, byte[] pcm, int sampleRate, ushort channels, ushort bitsPerSample)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);
        var blockAlign = (ushort)(channels * bitsPerSample / 8);
        var byteRate = sampleRate * blockAlign;

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + pcm.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write(bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(pcm.Length);
        writer.Write(pcm);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSecond;
        public uint AverageBytesPerSecond;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public UIntPtr User;
        public uint Flags;
        public uint Loops;
        public IntPtr Next;
        public UIntPtr Reserved;
    }

    [DllImport("winmm.dll", EntryPoint = "waveInOpen", ExactSpelling = true)]
    private static extern uint WaveInOpen(out IntPtr handle, uint deviceId, ref WaveFormatEx format,
        IntPtr callback, UIntPtr instance, uint flags);
    [DllImport("winmm.dll", EntryPoint = "waveInPrepareHeader", ExactSpelling = true)]
    private static extern uint WaveInPrepareHeader(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll", EntryPoint = "waveInUnprepareHeader", ExactSpelling = true)]
    private static extern uint WaveInUnprepareHeader(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll", EntryPoint = "waveInAddBuffer", ExactSpelling = true)]
    private static extern uint WaveInAddBuffer(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll", EntryPoint = "waveInStart", ExactSpelling = true)]
    private static extern uint WaveInStart(IntPtr handle);
    [DllImport("winmm.dll", EntryPoint = "waveInStop", ExactSpelling = true)]
    private static extern uint WaveInStop(IntPtr handle);
    [DllImport("winmm.dll", EntryPoint = "waveInReset", ExactSpelling = true)]
    private static extern uint WaveInReset(IntPtr handle);
    [DllImport("winmm.dll", EntryPoint = "waveInClose", ExactSpelling = true)]
    private static extern uint WaveInClose(IntPtr handle);
}
