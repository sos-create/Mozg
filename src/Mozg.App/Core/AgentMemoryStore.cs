using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mozg.Platform;

namespace Mozg.Core;

public sealed record MemoryEntry(
    DateTimeOffset Time,
    string Kind,
    string Content,
    int Importance = 1);

/// <summary>
/// Bounded, relevance-aware conversation memory. The JSONL journal remains backward
/// compatible with older Mozg versions; transient successful-action chatter is not
/// retained, while recent dialogue, failed attempts and learned skills are preserved.
/// </summary>
public sealed class AgentMemoryStore
{
    private const int MaximumContentCharacters = 2_400;
    private const int MaximumTailLines = 1_800;
    private const int MaximumTailBytes = 8 * 1024 * 1024;
    private const long CompactAtBytes = 4L * 1024 * 1024;
    private const long MaximumRetainedBytes = 5L * 1024 * 1024;

    private readonly string _historyPath = Path.Combine(AppPaths.Memory, "history.jsonl");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task AppendAsync(string kind, string content, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(content))
            return;

        var safeKind = kind.Trim().ToLowerInvariant();
        var safeContent = SanitizeContent(content);
        if (safeContent.Length == 0)
            return;

        var entry = new MemoryEntry(DateTimeOffset.Now, safeKind, safeContent, ImportanceFor(safeKind));
        var json = JsonSerializer.Serialize(entry);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_historyPath)!);

            // Avoid repeated identical status/error messages filling the journal.
            // User messages are never deduplicated because repetition can express intent.
            if (safeKind != "user" && File.Exists(_historyPath))
            {
                var tail = await ReadTailLinesAsync(_historyPath, 20, cancellationToken).ConfigureAwait(false);
                var duplicate = ParseEntries(tail)
                    .LastOrDefault(previous =>
                        previous.Kind.Equals(safeKind, StringComparison.OrdinalIgnoreCase) &&
                        previous.Content.Equals(safeContent, StringComparison.Ordinal) &&
                        (entry.Time - previous.Time).Duration() <= TimeSpan.FromMinutes(5));
                if (duplicate is not null)
                    return;
            }

            await File.AppendAllTextAsync(_historyPath, json + Environment.NewLine, cancellationToken).ConfigureAwait(false);
            if (new FileInfo(_historyPath).Length >= CompactAtBytes)
                await CompactUnsafeAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<MemoryEntry>> ReadRecentAsync(
        int count = 50,
        CancellationToken cancellationToken = default)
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
            return ParseEntries(lines);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Supplies recent conversation plus older memories that match the current goal.
    /// A small number of recent failures is always retained to help avoid repeating them.
    /// </summary>
    public async Task<IReadOnlyList<MemoryEntry>> ReadContextAsync(
        string topic,
        int maximumEntries = 10,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_historyPath))
                return Array.Empty<MemoryEntry>();

            var lines = await ReadTailLinesAsync(
                _historyPath,
                MaximumTailLines,
                cancellationToken).ConfigureAwait(false);
            var entries = ParseEntries(lines);
            if (entries.Count == 0)
                return Array.Empty<MemoryEntry>();

            var maximum = Math.Clamp(maximumEntries, 1, 20);
            var recentDialogue = entries
                .Where(entry => IsConversation(entry.Kind))
                .TakeLast(Math.Min(4, maximum))
                .ToList();

            var recentFailures = entries
                .Where(entry => entry.Kind == "action-failed")
                .TakeLast(Math.Min(2, Math.Max(0, maximum - recentDialogue.Count)))
                .ToList();

            var queryTokens = Tokenize(topic);
            var usedKeys = recentDialogue.Concat(recentFailures)
                .Select(EntryKey)
                .ToHashSet(StringComparer.Ordinal);

            // Older dialogue remains searchable by topic; only routine successful-action
            // telemetry is excluded. This preserves useful context beyond the last few turns.
            var relevant = entries
                .Where(entry => entry.Kind != "action-succeeded" &&
                                entry.Kind != "action-failed")
                .Select(entry => new
                {
                    Entry = entry,
                    Score = RelevanceScore(entry, queryTokens)
                })
                .Where(candidate => candidate.Score >= 0.16 &&
                                    !usedKeys.Contains(EntryKey(candidate.Entry)))
                .OrderByDescending(candidate => candidate.Score)
                .ThenByDescending(candidate => candidate.Entry.Time)
                .Take(Math.Max(0, maximum - recentDialogue.Count - recentFailures.Count))
                .Select(candidate => candidate.Entry);

            return recentDialogue
                .Concat(recentFailures)
                .Concat(relevant)
                .GroupBy(EntryKey, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(entry => entry.Time)
                .ToArray();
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
            MaximumTailLines,
            cancellationToken).ConfigureAwait(false);
        var entries = ParseEntries(lines);

        // Successful clicks/keypresses are execution telemetry, not useful long-term
        // memory. Keep the actual dialogue, recent failures, and durable learned skills.
        var retained = entries.Where(entry => IsConversation(entry.Kind)).TakeLast(1_000)
            .Concat(entries.Where(entry => entry.Kind == "action-failed").TakeLast(150))
            .Concat(entries.Where(entry => entry.Kind == "skill-learned").TakeLast(150))
            .Concat(entries.Where(entry => entry.Kind == "skill-not-learned").TakeLast(30))
            .Concat(entries.Where(entry =>
                !IsConversation(entry.Kind) &&
                entry.Kind != "action-succeeded" &&
                entry.Kind != "action-failed" &&
                entry.Kind != "skill-learned" &&
                entry.Kind != "skill-not-learned").TakeLast(80))
            .GroupBy(EntryKey, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(entry => entry.Time)
            .ToList();

        var serialized = retained
            .Select(entry => JsonSerializer.Serialize(entry with { Content = SanitizeContent(entry.Content) }))
            .ToList();

        // Keep the journal bounded even if old entries contain unusually large text.
        while (serialized.Count > 1 &&
               Encoding.UTF8.GetByteCount(string.Join(Environment.NewLine, serialized)) > MaximumRetainedBytes)
        {
            var oldestConversation = retained.FindIndex(entry => IsConversation(entry.Kind));
            if (oldestConversation < 0)
                retained.RemoveAt(0);
            else
                retained.RemoveAt(oldestConversation);

            serialized = retained
                .Select(entry => JsonSerializer.Serialize(entry with { Content = SanitizeContent(entry.Content) }))
                .ToList();
        }

        var temporary = _historyPath + ".tmp";
        await File.WriteAllLinesAsync(temporary, serialized, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, _historyPath, overwrite: true);
    }

    private static double RelevanceScore(MemoryEntry entry, HashSet<string> queryTokens)
    {
        if (queryTokens.Count == 0)
            return 0;

        var memoryTokens = Tokenize(entry.Content);
        if (memoryTokens.Count == 0)
            return 0;

        var overlap = memoryTokens.Count(queryTokens.Contains);
        var lexical = overlap / (double)queryTokens.Count;
        var importance = Math.Clamp(entry.Importance, 1, 6) / 6d;
        var ageDays = Math.Max(0, (DateTimeOffset.Now - entry.Time).TotalDays);
        var recency = 0.04 * Math.Exp(-ageDays / 90d);
        return lexical * (0.75 + importance * 0.25) + recency;
    }

    private static HashSet<string> Tokenize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return Regex.Split(value.ToLowerInvariant(), @"[^\p{L}\p{N}]+")
            .Where(token => token.Length >= 3)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<MemoryEntry> ParseEntries(IReadOnlyList<string> lines)
    {
        var entries = new List<MemoryEntry>(lines.Count);
        foreach (var line in lines)
        {
            try
            {
                var entry = JsonSerializer.Deserialize<MemoryEntry>(line);
                if (entry is not null && !string.IsNullOrWhiteSpace(entry.Kind) &&
                    !string.IsNullOrWhiteSpace(entry.Content))
                {
                    entries.Add(entry with
                    {
                        Kind = entry.Kind.Trim().ToLowerInvariant(),
                        Content = SanitizeContent(entry.Content),
                        Importance = entry.Importance <= 0 ? ImportanceFor(entry.Kind) : entry.Importance
                    });
                }
            }
            catch (JsonException)
            {
                // A truncated final line or a damaged old record must not break memory.
            }
        }

        return entries;
    }

    private static bool IsConversation(string kind) =>
        kind.Equals("user", StringComparison.OrdinalIgnoreCase) ||
        kind.Equals("assistant", StringComparison.OrdinalIgnoreCase);

    private static string EntryKey(MemoryEntry entry) =>
        $"{entry.Time.UtcDateTime.Ticks}|{entry.Kind}|{entry.Content}";

    private static int ImportanceFor(string kind) => kind switch
    {
        "user" => 6,
        "skill-learned" => 6,
        "assistant" => 4,
        "action-failed" => 4,
        "skill-not-learned" => 2,
        _ => 1
    };

    private static string SanitizeContent(string value)
    {
        var cleaned = new string(value.Where(character =>
            !char.IsControl(character) || character is '\r' or '\n' or '\t').ToArray()).Trim();
        return cleaned.Length <= MaximumContentCharacters
            ? cleaned
            : cleaned[..MaximumContentCharacters] + "…";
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
            var firstNewLine = text.IndexOf('\n');
            text = firstNewLine >= 0 ? text[(firstNewLine + 1)..] : string.Empty;
        }

        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .TakeLast(Math.Clamp(maximumLines, 1, MaximumTailLines))
            .Select(line => line.TrimEnd('\r'))
            .ToArray();
    }
}
