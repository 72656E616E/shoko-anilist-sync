namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>A watched Shoko episode and one AniList episode that Shoko links it to.</summary>
public sealed record LinkedEpisode(int ShokoEpisodeId, string Label, int AniListId, int Number);

/// <summary>The progress an AniList entry should reach, and the watched episodes that say so.</summary>
public sealed record Target(int AniListId, int Progress, IReadOnlyList<string> Episodes);

/// <summary>An AniList entry and the user's list status on it. A null status means "not on the list".</summary>
public sealed record AniListEntry(int Id, string Title, int? Episodes, string? Status, int Progress);

/// <summary>What will happen to one AniList entry. <see cref="Action"/> is "update" or "skip".</summary>
public sealed record PlanItem(
    int AniListId,
    string Title,
    string Action,
    string Reason,
    string? CurrentStatus,
    int CurrentProgress,
    string? NewStatus,
    int? NewProgress,
    IReadOnlyList<string> Episodes)
{
    public const string Update = "update";
    public const string Skip = "skip";
}

/// <summary>The rules. No I/O here.</summary>
public static class Planner
{
    /// <summary>One target per AniList entry: the highest linked episode number among the watched ones.</summary>
    public static IReadOnlyList<Target> Targets(IEnumerable<LinkedEpisode> episodes)
        => [.. episodes
            .GroupBy(e => e.AniListId)
            .OrderBy(g => g.Key)
            .Select(g => new Target(
                g.Key,
                g.Max(e => e.Number),
                [.. g.OrderBy(e => e.Number).Select(e => $"{e.Label} -> episode {e.Number}").Distinct()]))];

    public static PlanItem Decide(Target target, AniListEntry? entry)
    {
        if (entry is null)
            return new(target.AniListId, $"AniList {target.AniListId}", PlanItem.Skip,
                "AniList has no anime with this ID", null, 0, null, null, target.Episodes);

        PlanItem Skipped(string reason)
            => new(entry.Id, entry.Title, PlanItem.Skip, reason, entry.Status, entry.Progress, null, null, target.Episodes);

        if (entry.Status is "COMPLETED" or "DROPPED" or "REPEATING")
            return Skipped($"The entry is {entry.Status}");

        var total = entry.Episodes is > 0 ? entry.Episodes : null;
        var progress = total is { } max ? Math.Min(target.Progress, max) : target.Progress;
        if (progress <= entry.Progress)
            return Skipped($"AniList already has {entry.Progress}");

        var status = total is not null && progress >= total ? "COMPLETED" : "CURRENT";
        return new(entry.Id, entry.Title, PlanItem.Update, "Progress goes up",
            entry.Status, entry.Progress, status, progress, target.Episodes);
    }
}
