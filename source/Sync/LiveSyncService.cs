using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.User.Enums;
using Shoko.Abstractions.User.Events;
using Shoko.Abstractions.User.Services;

namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>Sends new watches. Watches that arrive together (a whole season) are sent together.</summary>
public class LiveSyncService(
    IUserDataService userData,
    ConfigurationProvider<PluginSettings> settings,
    ConfigurationProvider<ConnectionSettings> connection,
    SyncService sync,
    ILogger<LiveSyncService> logger) : BackgroundService
{
    private static readonly TimeSpan _quietTime = TimeSpan.FromSeconds(10);
    private readonly Channel<LinkedEpisode> _queue = Channel.CreateUnbounded<LinkedEpisode>();

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        userData.EpisodeUserDataSaved += OnSaved;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        userData.EpisodeUserDataSaved -= OnSaved;
        return base.StopAsync(cancellationToken);
    }

    /// <summary>
    /// A new watch: marked watched now. An un-watch or a rating is not one, and neither is the
    /// import of AniDB's MyList, which is old history: the history sync covers it, with a preview.
    /// </summary>
    internal static bool IsNewWatch(EpisodeUserDataSaveReason reason, bool watched, string? importSource)
        => watched
            && (reason & (EpisodeUserDataSaveReason.LastPlayedAt | EpisodeUserDataSaveReason.PlaybackCount)) != 0
            && !(reason.HasFlag(EpisodeUserDataSaveReason.Import) && string.Equals(importSource, "AniDB", StringComparison.OrdinalIgnoreCase));

    private void OnSaved(object? sender, EpisodeUserDataSavedEventArgs e)
    {
        try
        {
            if (!IsNewWatch(e.Reason, e.UserData.IsWatched, e.ImportSource))
                return;

            var account = connection.Load();
            if (!settings.Load().LiveSync || !account.IsConnected || account.ShokoUserId != e.User.LocalID)
                return;

            var watched = ShokoLibrary.Read([e.Episode]);
            foreach (var label in watched.Unlinked)
                logger.LogInformation("Not marked, Shoko has no AniList link for {Episode}.", label);
            foreach (var episode in watched.Linked)
                _queue.Writer.TryWrite(episode);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Live sync could not read a watched episode.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (await _queue.Reader.WaitToReadAsync(stoppingToken))
        {
            var batch = new List<LinkedEpisode>();
            do
            {
                while (_queue.Reader.TryRead(out var episode))
                    batch.Add(episode);
                await Task.Delay(_quietTime, stoppingToken);
            }
            while (_queue.Reader.Count > 0);

            try
            {
                var account = connection.Load();
                if (account.IsConnected)
                    await sync.Apply(account.AccessToken, Planner.Targets(batch), () => settings.Load().DryRun, null, stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError("Live sync failed for {Count} episodes: {Message}. The history sync can send them later.",
                    batch.Count, exception.Message);
            }
        }
    }
}
