namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>A Shoko episode and one AniList episode that Shoko links it to.</summary>
/// <param name="Regular">A normal episode, not a special or an extra.</param>
/// <param name="SeriesRating">The user's rating of the Shoko series, 1 to 10.</param>
/// <param name="EpisodeRating">The user's rating of this episode, 1 to 10.</param>
public sealed record LinkedEpisode(
    int ShokoEpisodeId,
    string Label,
    int AniListId,
    int Number,
    bool Watched = true,
    DateOnly? WatchedOn = null,
    bool Regular = true,
    bool HasFile = true,
    double? SeriesRating = null,
    double? EpisodeRating = null);

/// <summary>What Shoko says an AniList entry should look like.</summary>
/// <param name="Progress">0 when nothing was watched.</param>
/// <param name="Score">0 to 100, as AniList stores it.</param>
/// <param name="Plan">In the library and not started: may be added as planning.</param>
public sealed record Target(
    int AniListId,
    int Progress,
    IReadOnlyList<string> Episodes,
    DateOnly? Started = null,
    DateOnly? Finished = null,
    int? Score = null,
    bool Plan = false);

/// <summary>An AniList entry and the user's list status on it. A null status means "not on the list".</summary>
public sealed record AniListEntry(
    int Id,
    string Title,
    int? Episodes,
    string? Status,
    int Progress,
    int Score = 0,
    bool HasStartDate = false,
    bool HasEndDate = false);

/// <summary>What will happen to one AniList entry. A null "new" value is left as it is.</summary>
public sealed record PlanItem(
    int AniListId,
    string Title,
    string Action,
    string Reason,
    string? CurrentStatus,
    int CurrentProgress,
    string? NewStatus,
    int? NewProgress,
    IReadOnlyList<string> Episodes,
    int CurrentScore = 0,
    int? NewScore = null,
    DateOnly? StartDate = null,
    DateOnly? EndDate = null)
{
    public const string Update = "update";
    public const string Skip = "skip";

    /// <summary>The change in words, for the log and the page.</summary>
    public string Change => string.Join(", ", new[]
    {
        NewStatus is null ? null : $"status {NewStatus}",
        NewProgress is null ? null : $"progress {CurrentProgress} to {NewProgress}",
        NewScore is null ? null : $"score {CurrentScore} to {NewScore}",
        StartDate is null ? null : $"start {StartDate:yyyy-MM-dd}",
        EndDate is null ? null : $"end {EndDate:yyyy-MM-dd}",
    }.Where(part => part is not null));
}

/// <summary>The rules. No I/O here.</summary>
public static class Planner
{
    /// <summary>One target per AniList entry that Shoko has something to say about.</summary>
    public static IReadOnlyList<Target> Targets(IEnumerable<LinkedEpisode> episodes, bool planUnstarted = false)
        => [.. episodes
            .GroupBy(e => e.AniListId)
            .OrderBy(g => g.Key)
            .Select(g => TargetOf(g.Key, [.. g.OrderBy(e => e.Number)], planUnstarted))
            .Where(t => t.Progress > 0 || t.Score is not null || t.Plan)];

    private static Target TargetOf(int aniListId, IReadOnlyList<LinkedEpisode> episodes, bool planUnstarted)
    {
        var watched = episodes.Where(e => e.Watched).ToList();
        return new(
            aniListId,
            watched.Count == 0 ? 0 : watched.Max(e => e.Number),
            [.. watched.Select(e => $"{e.Label} -> episode {e.Number}").Distinct()],
            watched.Min(e => e.WatchedOn),
            watched.Max(e => e.WatchedOn),
            ScoreOf(episodes),
            planUnstarted && watched.Count == 0 && episodes.Any(e => e.HasFile));
    }

    // The series rating belongs to the entries of the normal episodes. An entry that only
    // specials link to (a recap, a short) takes the rating of those specials instead.
    private static int? ScoreOf(IReadOnlyList<LinkedEpisode> episodes)
    {
        var regular = episodes.Where(e => e.Regular).ToList();
        var ratings = (regular.Count > 0 ? regular.Select(e => e.SeriesRating).Distinct() : episodes.Select(e => e.EpisodeRating))
            .OfType<double>()
            .ToList();
        return ratings.Count == 0 ? null : (int)Math.Round(ratings.Average() * 10, MidpointRounding.AwayFromZero);
    }

    public static PlanItem Decide(Target target, AniListEntry? entry)
    {
        if (entry is null)
            return new(target.AniListId, $"AniList {target.AniListId}", PlanItem.Skip,
                "AniList has no anime with this ID", null, 0, null, null, target.Episodes);

        // Status and progress of these are never touched. The score still can be.
        var closed = entry.Status is "COMPLETED" or "DROPPED" or "REPEATING";
        var onList = entry.Status is not null;
        var total = entry.Episodes is > 0 ? entry.Episodes : null;
        var progress = total is { } max ? Math.Min(target.Progress, max) : target.Progress;
        var raises = !closed && progress > entry.Progress;
        var plans = !onList && target.Progress == 0 && target.Plan;
        // A score alone never adds an entry to the list.
        var score = target.Score is { } value && value != entry.Score && (onList || raises || plans) ? target.Score : null;

        if (!raises && !plans && score is null)
        {
            var reason = closed ? $"The entry is {entry.Status}"
                : onList ? $"AniList already has {entry.Progress}"
                : "Not on your list";
            return new(entry.Id, entry.Title, PlanItem.Skip, reason, entry.Status, entry.Progress, null, null,
                target.Episodes, entry.Score);
        }

        var status = raises ? total is not null && progress >= total ? "COMPLETED" : "CURRENT"
            : plans ? "PLANNING" : null;
        return new(entry.Id, entry.Title, PlanItem.Update,
            raises ? "Progress goes up" : plans ? "In the library, not started" : "Score changes",
            entry.Status, entry.Progress, status, raises ? progress : null, target.Episodes, entry.Score, score,
            // Dates are only filled in, never replaced.
            raises && !entry.HasStartDate ? target.Started : null,
            status == "COMPLETED" && !entry.HasEndDate ? target.Finished : null);
    }
}
