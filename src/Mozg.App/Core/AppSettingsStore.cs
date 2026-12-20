using System.IO;
using System.Text.Json;
using Mozg.Platform;

namespace Mozg.Core;

public sealed record MozgAppSettings(
    bool CameraEnabled = false,
    bool ContinuousListeningEnabled = false);

public sealed class AppSettingsStore
{
    private readonly string _path = Path.Combine(AppPaths.EnsureDirectory("Settings"), "settings.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<MozgAppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
                return new MozgAppSettings();

            try
            {
                var json = await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Deserialize<MozgAppSettings>(json) ?? new MozgAppSettings();
            }
            catch (JsonException)
            {
                var backup = _path + ".corrupt-" + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
                try { File.Move(_path, backup, overwrite: true); }
                catch (IOException) { }
                return new MozgAppSettings();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(MozgAppSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + ".tmp";
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
