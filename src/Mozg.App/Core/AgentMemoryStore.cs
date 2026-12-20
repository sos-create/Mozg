using System.IO;
using System.Text.Json;
using Mozg.Platform;

namespace Mozg.Core;

public sealed record MemoryEntry(DateTimeOffset Time, string Kind, string Content);

public sealed class AgentMemoryStore
{
    private readonly string _historyPath = Path.Combine(AppPaths.Memory, "history.jsonl");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task AppendAsync(string kind, string content, CancellationToken cancellationToken = default)
    {
        var entry = new MemoryEntry(DateTimeOffset.Now, kind, content);
        var json = JsonSerializer.Serialize(entry);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await File.AppendAllTextAsync(_historyPath, json + Environment.NewLine, cancellationToken);

            var info = new FileInfo(_historyPath);
            if (info.Length > 4 * 1024 * 1024)
            {
                var lines = await File.ReadAllLinesAsync(_historyPath, cancellationToken).ConfigureAwait(false);
                var temporary = _historyPath + ".tmp";
                await File.WriteAllLinesAsync(temporary, lines.TakeLast(5000), cancellationToken).ConfigureAwait(false);
                File.Move(temporary, _historyPath, overwrite: true);
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MemoryEntry>> ReadRecentAsync(int count = 50, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(_historyPath)) return Array.Empty<MemoryEntry>();
            var lines = await File.ReadAllLinesAsync(_historyPath, cancellationToken);
            return lines.TakeLast(Math.Clamp(count, 1, 500))
                .Select(line => { try { return JsonSerializer.Deserialize<MemoryEntry>(line); } catch (JsonException) { return null; } })
                .Where(entry => entry is not null).Cast<MemoryEntry>().ToArray();
        }
        finally { _gate.Release(); }
    }
}
