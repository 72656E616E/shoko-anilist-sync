using System.Text.Json;
using Shoko.Abstractions.User.Enums;
using Shoko.Plugin.AnilistSync.AniList;
using Shoko.Plugin.AnilistSync.Sync;
using Xunit;

namespace Shoko.Plugin.AnilistSync.Tests;

public class PlannerTests
{
    private static Target Target(int progress) => new(21, progress, ["One Piece E1"]);

    private static AniListEntry Entry(string? status, int progress, int? episodes = null) => new(21, "ONE PIECE", episodes, status, progress);

    [Fact]
    public void OneAnimeLinkedToSeveralEntriesGivesOneTargetEach()
    {
        // One Piece: regular episodes on entry 21, special 23 on entry 21485.
        var targets = Planner.Targets(
        [
            new(1, "One Piece E1", 21, 1),
            new(2, "One Piece E1100", 21, 1100),
            new(3, "One Piece S23", 21485, 1),
        ]);

        Assert.Equal([(21, 1100), (21485, 1)], targets.Select(t => (t.AniListId, t.Progress)));
    }

    [Theory]
    [InlineData("COMPLETED")]
    [InlineData("DROPPED")]
    [InlineData("REPEATING")]
    public void FinishedDroppedAndRewatchedEntriesAreLeftAlone(string status)
        => Assert.Equal(PlanItem.Skip, Planner.Decide(Target(10), Entry(status, 1)).Action);

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    public void ProgressNeverGoesDown(int current)
        => Assert.Equal(PlanItem.Skip, Planner.Decide(Target(10), Entry("CURRENT", current)).Action);

    [Theory]
    [InlineData(null)]
    [InlineData("PLANNING")]
    [InlineData("PAUSED")]
    public void ANewWatchMakesTheEntryCurrent(string? status)
    {
        var item = Planner.Decide(Target(5), Entry(status, 0, 12));

        Assert.Equal((PlanItem.Update, "CURRENT", 5), (item.Action, item.NewStatus, item.NewProgress));
    }

    [Fact]
    public void TheLastEpisodeCompletesTheEntryAndProgressStopsAtTheTotal()
    {
        var item = Planner.Decide(Target(13), Entry("CURRENT", 3, 12));

        Assert.Equal(("COMPLETED", 12), (item.NewStatus, item.NewProgress));
    }

    [Fact]
    public void AnUnknownTotalNeverCompletes()
        => Assert.Equal("CURRENT", Planner.Decide(Target(2000), Entry("CURRENT", 1)).NewStatus);

    [Fact]
    public void AnEntryAniListDoesNotHaveIsSkipped()
        => Assert.Equal(PlanItem.Skip, Planner.Decide(Target(1), null).Action);
}

public class DateScoreAndPlanningTests
{
    private static readonly DateOnly _first = new(2026, 10, 19);
    private static readonly DateOnly _last = new(2026, 12, 19);

    private static LinkedEpisode Episode(int number, int entry = 21, bool watched = true, DateOnly? on = null,
        bool regular = true, bool file = true, double? series = null, double? episode = null)
        => new(number, $"E{number}", entry, number, watched, on, regular, file, series, episode);

    [Fact]
    public void DatesAreTheFirstAndLastWatch()
    {
        var target = Assert.Single(Planner.Targets([Episode(1, on: _first), Episode(2, on: _last)]));
        var item = Planner.Decide(target, new(21, "t", 2, null, 0));

        Assert.Equal((_first, _last), (item.StartDate, item.EndDate));
    }

    [Fact]
    public void DatesAreNeverReplacedAndAnOpenEntryHasNoEnd()
    {
        var target = new Target(21, 2, [], _first, _last);

        Assert.Null(Planner.Decide(target, new(21, "t", 12, "CURRENT", 1, HasStartDate: true)).StartDate);
        Assert.Null(Planner.Decide(target, new(21, "t", 12, "CURRENT", 1)).EndDate);
    }

    [Fact]
    public void AnUnstartedAnimeWithFilesIsPlanned()
    {
        var target = Assert.Single(Planner.Targets([Episode(1, watched: false)], planUnstarted: true));
        var item = Planner.Decide(target, new(21, "t", 12, null, 0));

        Assert.Equal(("PLANNING", null), (item.NewStatus, item.NewProgress));
        Assert.Equal(PlanItem.Skip, Planner.Decide(target, new(21, "t", 12, "PAUSED", 0)).Action);
    }

    [Fact]
    public void NothingIsPlannedWithoutFilesOrWhenTurnedOff()
    {
        Assert.Empty(Planner.Targets([Episode(1, watched: false, file: false)], planUnstarted: true));
        Assert.Empty(Planner.Targets([Episode(1, watched: false)]));
    }

    [Fact]
    public void TheSeriesRatingStaysOnTheNormalEpisodesEntry()
    {
        var targets = Planner.Targets(
        [
            Episode(1, series: 8.5),
            Episode(1, entry: 182469, regular: false, series: 8.5),
            Episode(1, entry: 21485, regular: false, series: 8.5, episode: 6),
        ]);

        Assert.Equal([(21, 85), (21485, 60), (182469, null)], targets.Select(t => (t.AniListId, t.Score)));
    }

    [Fact]
    public void AScoreReachesACompletedEntryAndChangesNothingElse()
    {
        var item = Planner.Decide(new(21, 12, [], _first, _last, 90), new(21, "t", 12, "COMPLETED", 12, 70));

        Assert.Equal((90, null, null, null), (item.NewScore, item.NewStatus, item.NewProgress, item.EndDate));
        Assert.Equal(["id", "score"], AniListClient.Variables(item).Keys);
    }

    [Fact]
    public void AScoreAloneNeverAddsAnEntry()
        => Assert.Equal(PlanItem.Skip, Planner.Decide(new(21, 0, [], Score: 90), new(21, "t", 12, null, 0)).Action);

    [Fact]
    public void ReadsScoreAndDates()
    {
        using var json = JsonDocument.Parse("""{"id":21,"title":{"romaji":"t"},"episodes":12,"mediaListEntry":{"status":"CURRENT","progress":3,"score":85,"startedAt":{"year":2026},"completedAt":{"year":null}}}""");

        Assert.Equal(new AniListEntry(21, "t", 12, "CURRENT", 3, 85, true, false), AniListClient.ReadEntry(json.RootElement));
    }
}

public class AutoSyncTests
{
    private static readonly DateTime _now = new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(null, null, 10080, true)]
    [InlineData(9, null, 10, false)]
    [InlineData(10, null, 10, true)]
    [InlineData(1439, null, 1440, false)]
    [InlineData(20000, 5, 10080, false)]
    [InlineData(59, null, 7, false)]
    public void RunsWhenTheIntervalHasPassed(int? sinceRun, int? sinceAttempt, int minutes, bool due)
    {
        static DateTime? Ago(int? m) => m is { } value ? _now.AddMinutes(-value) : null;

        Assert.Equal(due, AutoSyncService.IsDue(_now, Ago(sinceRun), Ago(sinceAttempt), minutes));
    }
}

public class LinkResolverTests
{
    [Fact]
    public void ReadsTheEntryAndNumberFromShokosEpisodeId()
        => Assert.Equal((21485, 1), LinkResolver.Resolve("88002561", "21485", null));

    [Fact]
    public void WorksWithoutTheSeriesId()
        => Assert.Equal((21, 4), LinkResolver.Resolve("86020", null, null));

    [Fact]
    public void PrefersTheNumberOfTheLink()
        => Assert.Equal((21, 7), LinkResolver.Resolve("86020", "21", 7));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a number")]
    public void AnEmptyLinkGivesNothing(string? id)
        => Assert.Null(LinkResolver.Resolve(id, null, null));
}

public class LiveSyncTests
{
    [Theory]
    [InlineData(EpisodeUserDataSaveReason.LastPlayedAt, true, null, true)]
    [InlineData(EpisodeUserDataSaveReason.PlaybackCount, true, null, true)]
    [InlineData(EpisodeUserDataSaveReason.LastPlayedAt, false, null, false)]
    [InlineData(EpisodeUserDataSaveReason.UserRating, true, null, false)]
    [InlineData(EpisodeUserDataSaveReason.Import | EpisodeUserDataSaveReason.LastPlayedAt, true, "AniDB", false)]
    [InlineData(EpisodeUserDataSaveReason.Import | EpisodeUserDataSaveReason.LastPlayedAt, true, "Plex", true)]
    public void OnlyNewWatchesAreSent(EpisodeUserDataSaveReason reason, bool watched, string? source, bool expected)
        => Assert.Equal(expected, LiveSyncService.IsNewWatch(reason, watched, source));
}

public class OAuthStateTests
{
    [Fact]
    public void AStateWorksOnce()
    {
        var states = new OAuthStates();
        var state = states.Create(1, "http://localhost:8111/plugin/anilist-sync/oauth/callback");

        Assert.Equal(1, states.Take(state)?.ShokoUserId);
        Assert.Null(states.Take(state));
        Assert.Null(states.Take("unknown"));
    }
}

public class AniListClientTests
{
    [Fact]
    public void ReadsAnEntryThatIsNotOnTheList()
    {
        using var json = JsonDocument.Parse("""{"id":21,"title":{"romaji":"ONE PIECE"},"episodes":null,"mediaListEntry":null}""");

        Assert.Equal(new AniListEntry(21, "ONE PIECE", null, null, 0), AniListClient.ReadEntry(json.RootElement));
    }
}
