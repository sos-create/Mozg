using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mozg.Platform;

namespace Mozg.Core;

public sealed record LearnedSkill(
    string Goal,
    DateTimeOffset SavedAt,
    IReadOnlyList<string> Actions,
    int SuccessfulUses = 1);

public sealed class SkillStore
{
    private readonly string _path = Path.Combine(AppPaths.EnsureDirectory("Skills"), "learned-skills.json");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<LearnedSkill>> FindRelevantAsync(
        string goal,
        int maximum = 3,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var skills = await ReadAllUnsafeAsync(cancellationToken).ConfigureAwait(false);
            var queryTokens = Tokenize(goal);
            if (queryTokens.Count == 0) return Array.Empty<LearnedSkill>();

            return skills
                .Select(skill => new
                {
                    Skill = skill,
                    Score = Similarity(queryTokens, Tokenize(skill.Goal))
                })
                .Where(item => item.Score >= 0.12)
                .OrderByDescending(item => item.Score)
                .ThenByDescending(item => item.Skill.SuccessfulUses)
                .Take(Math.Clamp(maximum, 1, 8))
                .Select(item => item.Skill)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveSuccessfulAsync(
        string goal,
        IReadOnlyList<string> actions,
        CancellationToken cancellationToken = default)
    {
        var normalizedGoal = Normalize(goal);
        var normalizedActions = actions
            .Where(action => !string.IsNullOrWhiteSpace(action))
            .Take(12)
            .Select(action => action.Length > 240 ? action[..240] : action)
            .ToArray();

        if (normalizedGoal.Length < 4 || normalizedActions.Length == 0)
            return;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var skills = (await ReadAllUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var existingIndex = skills.FindIndex(skill =>
                string.Equals(Normalize(skill.Goal), normalizedGoal, StringComparison.OrdinalIgnoreCase));

            if (existingIndex >= 0)
            {
                var old = skills[existingIndex];
                skills[existingIndex] = old with
                {
                    SavedAt = DateTimeOffset.Now,
                    Actions = normalizedActions,
                    SuccessfulUses = Math.Min(old.SuccessfulUses + 1, 1000)
                };
            }
            else
            {
                skills.Add(new LearnedSkill(normalizedGoal, DateTimeOffset.Now, normalizedActions));
            }

            // Keep the most recent 300 learned skills to prevent unbounded growth.
            var bounded = skills.OrderByDescending(skill => skill.SavedAt).Take(300).ToArray();
            var temporary = _path + ".tmp";
            var json = JsonSerializer.Serialize(bounded, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyList<LearnedSkill>> ReadAllUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path)) return Array.Empty<LearnedSkill>();

        try
        {
            var json = await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<List<LearnedSkill>>(json) ?? [];
        }
        catch (JsonException)
        {
            var backup = _path + ".corrupt-" + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
            try { File.Move(_path, backup, overwrite: true); }
            catch (IOException) { }
            return Array.Empty<LearnedSkill>();
        }
    }

    private static HashSet<string> Tokenize(string value) =>
        Regex.Matches(Normalize(value).ToLowerInvariant(), @"[\p{L}\p{N}]{2,}")
            .Select(match => match.Value)
            .Where(token => token.Length > 1)
            .ToHashSet(StringComparer.Ordinal);

    private static double Similarity(HashSet<string> first, HashSet<string> second)
    {
        if (first.Count == 0 || second.Count == 0) return 0;
        var intersection = first.Intersect(second).Count();
        return 2.0 * intersection / (first.Count + second.Count);
    }

    private static string Normalize(string value) =>
        Regex.Replace(value ?? "", @"\s+", " ").Trim();
}
