using System.Reflection;
using System.Runtime.InteropServices;

namespace Mozg.Platform;

public sealed class SpeechOutputService
{
    public Task SpeakRussianAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Нечего озвучивать.", nameof(text));

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            SpeakRussian(text);
        }, cancellationToken);
    }

    private static void SpeakRussian(string text)
    {
        var sapiType = Type.GetTypeFromProgID("SAPI.SpVoice", throwOnError: false);
        if (sapiType is null)
            throw new PlatformNotSupportedException("В Windows не найден системный интерфейс речи SAPI.");

        object? voice = null;
        object? russianVoices = null;
        try
        {
            voice = Activator.CreateInstance(sapiType)
                ?? throw new InvalidOperationException("Не удалось создать системный голос Windows.");

            russianVoices = sapiType.InvokeMember(
                "GetVoices",
                BindingFlags.InvokeMethod,
                binder: null,
                target: voice,
                args: ["Language=0419", ""]);

            var countValue = russianVoices?.GetType().InvokeMember(
                "Count", BindingFlags.GetProperty, binder: null, target: russianVoices, args: null);
            var count = countValue is int value ? value : 0;
            if (count > 0)
            {
                var russianVoice = russianVoices!.GetType().InvokeMember(
                    "Item", BindingFlags.InvokeMethod, binder: null, target: russianVoices, args: [0]);
                sapiType.InvokeMember("Voice", BindingFlags.SetProperty, binder: null, target: voice, args: [russianVoice]);
            }

            sapiType.InvokeMember("Rate", BindingFlags.SetProperty, binder: null, target: voice, args: [0]);
            sapiType.InvokeMember("Volume", BindingFlags.SetProperty, binder: null, target: voice, args: [100]);
            sapiType.InvokeMember("Speak", BindingFlags.InvokeMethod, binder: null, target: voice, args: [text, 0]);
        }
        catch (TargetInvocationException ex)
        {
            throw new InvalidOperationException($"Windows не смогла озвучить ответ: {ex.InnerException?.Message ?? ex.Message}", ex);
        }
        finally
        {
            if (russianVoices is not null && Marshal.IsComObject(russianVoices))
                Marshal.FinalReleaseComObject(russianVoices);
            if (voice is not null && Marshal.IsComObject(voice))
                Marshal.FinalReleaseComObject(voice);
        }
    }
}
