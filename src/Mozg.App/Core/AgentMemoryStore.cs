using System.IO;
using System.Text;
using System.Text.Json;
using Mozg.Platform;

namespace Mozg.Core;

public sealed record MemoryEntry(DateTimeOffset Time, string Kind, string Content);

public sealed class AgentMemoryStore
{
    private const int MaximumRecentEntries = 10_000;
    private const long CompactAtBytes = 16L * 1024 * 1024;
    private const int MaximumTailBytes = 4 * 1024 * 1024;

    private readonly string _historyPath = Path.Combine(AppPaths.Memory, "history.jsonl");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task AppendAsync(string kind, string content, CancellationToken cancellationToken = default)
    {
        var entry = new MemoryEntry(DateTimeOffset.Now, kind, content);
        var json = JsonSerializer.Serialize(entry);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await File.AppendAllTextAsync(_historyPath, json + Environment.NewLine, cancellationToken).ConfigureAwait(false);
            if (new FileInfo(_historyPath).Length >= CompactAtBytes)
                await CompactUnsafeAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<MemoryEntry>> ReadRecentAsync(int count = 50, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_historyPath))
                return Array.Empty<MemoryEntry>();

            var lines = await ReadTailLinesAsync(
                _historyPath,
                Math.Clamp(count, 1, 500),
                cancellationToken).ConfigureAwait(false);

            var entries = new List<MemoryEntry>(lines.Count);
            foreach (var line in lines)
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<MemoryEntry>(line);
                    if (entry is not null) entries.Add(entry);
                }
                catch (JsonException) { }
            }

            return entries;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CompactUnsafeAsync(CancellationToken cancellationToken)
    {
        var lines = await ReadTailLinesAsync(
            _historyPath,
            MaximumRecentEntries,
            cancellationToken).ConfigureAwait(false);
        var temporary = _historyPath + ".tmp";
        await File.WriteAllLinesAsync(temporary, lines, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, _historyPath, overwrite: true);
    }

    private static async Task<IReadOnlyList<string>> ReadTailLinesAsync(
        string path,
        int maximumLines,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var start = Math.Max(0, stream.Length - MaximumTailBytes);
        stream.Seek(start, SeekOrigin.Begin);

        using var reader = new StreamReader(
            stream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 16 * 1024,
            leaveOpen: true);

        var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        if (start > 0)
        {
            // Discard the first partial line because the read began in the middle of UTF-8 data.
            var firstNewLine = text.IndexOf('\n');
            text = firstNewLine >= 0 ? text[(firstNewLine + 1)..] : "";
        }

        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .TakeLast(Math.Clamp(maximumLines, 1, MaximumRecentEntries))
            .Select(line => line.TrimEnd('\r'))
            .ToArray();
    }
}
