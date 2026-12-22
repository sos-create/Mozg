using System.IO;
using System.Text.Json;
using Mozg.Platform;

namespace Mozg.Core;

public sealed record PendingAgentTask(
    string Goal,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    int LastCompletedStep,
    string LastActionResult,
    IReadOnlyList<string> ActionHistory,
    bool HadFailedAction = false);

public sealed class PendingTaskStore
{
    private readonly string _path = Path.Combine(AppPaths.EnsureDirectory("Tasks"), "pending-task.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<PendingAgentTask?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path)) return null;
            try
            {
                var json = await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false);
                return JsonSerializer.Deserialize<PendingAgentTask>(json);
            }
            catch (JsonException)
            {
                var backup = _path + ".corrupt-" + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
                try { File.Move(_path, backup, overwrite: true); }
                catch (IOException) { }
                return null;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(PendingAgentTask task, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var temporary = _path + ".tmp";
            var json = JsonSerializer.Serialize(task, JsonOptions);
            await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, _path, overwrite: true);
        }
        finally { _gate.Release(); }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(_path)) File.Delete(_path);
        }
        finally { _gate.Release(); }
    }
}
