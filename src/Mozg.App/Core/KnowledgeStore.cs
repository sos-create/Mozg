using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mozg.Platform;

namespace Mozg.Core;

public sealed record KnowledgeEntry(
    DateTimeOffset SavedAt,
    string Topic,
    string Source,
    string Content);

public sealed class KnowledgeStore
{
    private readonly string _path = Path.Combine(AppPaths.EnsureDirectory("Knowledge"), "knowledge.jsonl");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task SaveAsync(
        string topic,
        string source,
        string content,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length < 100)
            return;

        var entry = new KnowledgeEntry(
            DateTimeOffset.Now,
            Limit(topic, 300),
            Limit(source, 1200),
            Limit(content, 7000));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var json = JsonSerializer.Serialize(entry);
            await File.AppendAllTextAsync(_path, json + Environment.NewLine, cancellationToken).ConfigureAwait(false);
            await TrimIfNeededAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<KnowledgeEntry>> FindRelevantAsync(
        string query,
        int maximum = 4,
        int maximumCharacters = 8000,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
                return Array.Empty<KnowledgeEntry>();

            var entries = new List<KnowledgeEntry>();
            foreach (var line in await File.ReadAllLinesAsync(_path, cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    var entry = JsonSerializer.Deserialize<KnowledgeEntry>(line);
                    if (entry is not null)
                    {
                        // Older or manually edited JSONL files may contain explicit nulls
                        // even though the current record declares these fields non-nullable.
                        entries.Add(entry with
                        {
                            Topic = entry.Topic ?? string.Empty,
                            Source = entry.Source ?? string.Empty,
                            Content = entry.Content ?? string.Empty
                        });
                    }
                }
                catch (JsonException) { }
            }

            var queryTokens = Tokenize(query);
            if (queryTokens.Count == 0) return Array.Empty<KnowledgeEntry>();

            var ranked = entries
                .Select(entry => new
                {
                    Entry = entry,
                    Score = Similarity(queryTokens, Tokenize(entry.Topic + " " + entry.Content))
                })
                .Where(item => item.Score >= 0.06)
                .OrderByDescending(item => item.Score)
                .ThenByDescending(item => item.Entry.SavedAt)
                .Take(Math.Clamp(maximum, 1, 10))
                .Select(item => item.Entry)
                .ToList();

            var output = new List<KnowledgeEntry>();
            var total = 0;
            foreach (var entry in ranked)
            {
                var cost = entry.Topic.Length + entry.Source.Length + entry.Content.Length;
                if (total + cost > maximumCharacters && output.Count > 0) continue;
                if (cost > maximumCharacters)
                    output.Add(entry with { Content = entry.Content[..Math.Max(0, maximumCharacters - entry.Topic.Length - entry.Source.Length)] });
                else
                    output.Add(entry);
                total += Math.Min(cost, maximumCharacters);
                if (total >= maximumCharacters) break;
            }

            return output;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task TrimIfNeededAsync(CancellationToken cancellationToken)
    {
        var lines = await File.ReadAllLinesAsync(_path, cancellationToken).ConfigureAwait(false);
        if (lines.Length <= 500) return;

        var keep = lines.TakeLast(500);
        var temporary = _path + ".tmp";
        await File.WriteAllLinesAsync(temporary, keep, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, _path, overwrite: true);
    }

    private static HashSet<string> Tokenize(string value) =>
        Regex.Matches(value.ToLowerInvariant(), @"[\p{L}\p{N}]{2,}")
            .Select(match => match.Value)
            .ToHashSet(StringComparer.Ordinal);

    private static double Similarity(HashSet<string> first, HashSet<string> second)
    {
        if (first.Count == 0 || second.Count == 0) return 0;
        var intersection = first.Intersect(second).Count();
        return 2.0 * intersection / (first.Count + second.Count);
    }

    private static string Limit(string? value, int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximum);
        var normalized = value ?? string.Empty;
        return normalized.Length <= maximum ? normalized : normalized[..maximum];
    }
}
