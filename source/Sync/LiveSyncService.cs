using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.User.Enums;
using Shoko.Abstractions.User.Events;
using Shoko.Abstractions.User.Services;

namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>Sends new watches and ratings. Those that arrive together (a whole season) are sent together.</summary>
public class LiveSyncService(
    IUserDataService userData,
    ConfigurationProvider<PluginSettings> settings,
    ConfigurationProvider<ConnectionSettings> connection,
    SyncService sync,
    ShokoLibrary library,
    IUserService users,
    ILogger<LiveSyncService> logger) : BackgroundService
{
    private static readonly TimeSpan _quietTime = TimeSpan.FromSeconds(10);
    // Only the entries something happened to are sent, never the rest of the series.
    private readonly Channel<(int SeriesId, int AniListId)> _queue = Channel.CreateUnbounded<(int, int)>();

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        userData.EpisodeUserDataSaved += OnSaved;
        userData.SeriesUserDataSaved += OnSeriesSaved;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        userData.EpisodeUserDataSaved -= OnSaved;
        userData.SeriesUserDataSaved -= OnSeriesSaved;
        return base.StopAsync(cancellationToken);
    }

    /// <summary>
    /// A new watch: marked watched now. An un-watch is not one, and neither is the import of
    /// AniDB's MyList, which is old history: the history sync covers it, with a preview.
    /// </summary>
    internal static bool IsNewWatch(EpisodeUserDataSaveReason reason, bool watched, string? importSource)
        => watched
            && (reason & (EpisodeUserDataSaveReason.LastPlayedAt | EpisodeUserDataSaveReason.PlaybackCount)) != 0
            && !IsFromAniDb(reason.HasFlag(EpisodeUserDataSaveReason.Import), importSource);

    private static bool IsFromAniDb(bool import, string? source)
        => import && string.Equals(source, "AniDB", StringComparison.OrdinalIgnoreCase);

    private void OnSaved(object? sender, EpisodeUserDataSavedEventArgs e)
    {
        try
        {
            var watch = IsNewWatch(e.Reason, e.UserData.IsWatched, e.ImportSource);
            var rating = e.Reason.HasFlag(EpisodeUserDataSaveReason.UserRating) && settings.Load().SendScores
                && !IsFromAniDb(e.Reason.HasFlag(EpisodeUserDataSaveReason.Import), e.ImportSource);
            if ((!watch && !rating) || !Listens(e.User.LocalID))
                return;

            var links = ShokoLibrary.Links(e.Episode);
            if (links.Count == 0)
                logger.LogInformation("Not marked, Shoko has no AniList link for {Series}, episode {Number}.",
                    e.Episode.Series?.Title, e.Episode.EpisodeNumber);
            foreach (var (aniListId, _) in links)
                _queue.Writer.TryWrite((e.Episode.ShokoSeriesID, aniListId));
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Live sync could not read an episode.");
        }
    }

    private void OnSeriesSaved(object? sender, SeriesUserDataSavedEventArgs e)
    {
        try
        {
            if (!e.Reason.HasFlag(SeriesUserDataSaveReason.UserRating) || e.UserData.UserRating is null
                || IsFromAniDb(e.Reason.HasFlag(SeriesUserDataSaveReason.Import), e.ImportSource)
                || !settings.Load().SendScores || !Listens(e.User.LocalID))
                return;

            var ids = e.Series.Episodes
                .Where(episode => episode.Type == EpisodeType.Episode)
                .SelectMany(ShokoLibrary.Links)
                .Select(link => link.AniListId)
                .Distinct();
            foreach (var aniListId in ids)
                _queue.Writer.TryWrite((e.Series.LocalID, aniListId));
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Live sync could not read a rating.");
        }
    }

    private bool Listens(int userId)
    {
        var account = connection.Load();
        return settings.Load().LiveSync && account.IsConnected && account.ShokoUserId == userId;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (await _queue.Reader.WaitToReadAsync(stoppingToken))
        {
            var batch = new HashSet<(int SeriesId, int AniListId)>();
            do
            {
                while (_queue.Reader.TryRead(out var changed))
                    batch.Add(changed);
                await Task.Delay(_quietTime, stoppingToken);
            }
            while (_queue.Reader.Count > 0);

            try
            {
                var account = connection.Load();
                if (account.IsConnected && users.GetUserByID(account.ShokoUserId) is { } user)
                {
                    var ids = batch.Select(b => b.AniListId).ToHashSet();
                    var episodes = library.ReadSeries(user, batch.Select(b => b.SeriesId));
                    var targets = Planner.Targets(episodes.Linked.Where(e => ids.Contains(e.AniListId)));
                    if (!settings.Load().SendScores)
                        targets = [.. targets.Select(t => t with { Score = null })];
                    await sync.Apply(account.AccessToken, targets, () => settings.Load().DryRun, null, stoppingToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError("Live sync failed for {Count} entries: {Message}. The history sync can send them later.",
                    batch.Count, exception.Message);
            }
        }
    }
}
