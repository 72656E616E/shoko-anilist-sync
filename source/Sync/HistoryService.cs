using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.User;

namespace Shoko.Plugin.AnilistSync.Sync;

public sealed record Preview(Guid Id, IReadOnlyList<PlanItem> Items, IReadOnlyList<string> Unlinked);

public sealed record SendJob(bool Running, bool DryRun, int Total, IReadOnlyList<SyncResult> Results, string? Error);

/// <summary>The history sync: a preview of every item, then sending exactly those items.</summary>
public class HistoryService(
    ShokoLibrary library,
    SyncService sync,
    ConfigurationProvider<PluginSettings> settings,
    IHostApplicationLifetime lifetime,
    ILogger<HistoryService> logger)
{
    private readonly object _lock = new();
    private (Preview Preview, IReadOnlyList<Target> Targets, int UserId)? _last;
    private SendJob? _job;

    public SendJob? Job
    {
        get
        {
            lock (_lock)
                return _job;
        }
    }

    public async Task<Preview> CreatePreview(IUser user, string accessToken, CancellationToken token)
    {
        var (episodes, targets) = Read(user);
        var preview = new Preview(Guid.NewGuid(), await sync.Plan(accessToken, targets, token), episodes.Unlinked);
        lock (_lock)
            _last = (preview, targets, user.LocalID);
        return preview;
    }

    /// <summary>The history sync without a preview. It leaves the page's preview usable.</summary>
    public async Task RunAutomatic(IUser user, string accessToken, CancellationToken token)
    {
        var (_, targets) = Read(user);
        var ids = (await sync.Plan(accessToken, targets, token))
            .Where(i => i.Action == PlanItem.Update)
            .Select(i => i.AniListId)
            .ToHashSet();
        logger.LogInformation("Automatic sync: {Count} AniList entries to change.", ids.Count);
        if (ids.Count > 0)
            await sync.Apply(accessToken, [.. targets.Where(t => ids.Contains(t.AniListId))], () => settings.Load().DryRun, null, token);
    }

    private (LibraryEpisodes Episodes, IReadOnlyList<Target> Targets) Read(IUser user)
    {
        var current = settings.Load();
        var episodes = library.ReadAll(user);
        var targets = Planner.Targets(episodes.Linked, current.PlanUnstarted);
        if (!current.SendScores)
            targets = [.. targets.Select(t => t with { Score = null }).Where(t => t.Progress > 0 || t.Plan)];
        return (episodes, targets);
    }

    /// <returns>False when the preview is not the latest one of this user, or a send is running.</returns>
    public bool Send(Guid previewId, int userId, string accessToken)
    {
        IReadOnlyList<Target> targets;
        lock (_lock)
        {
            if (_job?.Running == true || _last is not { } last || last.Preview.Id != previewId || last.UserId != userId)
                return false;

            var ids = last.Preview.Items.Where(i => i.Action == PlanItem.Update).Select(i => i.AniListId).ToHashSet();
            targets = [.. last.Targets.Where(t => ids.Contains(t.AniListId))];
            _job = new(true, settings.Load().DryRun, targets.Count, [], null);
            _last = null;
        }

        _ = Task.Run(() => Run(accessToken, targets));
        return true;
    }

    private async Task Run(string accessToken, IReadOnlyList<Target> targets)
    {
        // The dry run setting is fixed at the start: what the user confirmed is what happens.
        var dryRun = Job!.DryRun;
        string? error = null;
        try
        {
            await sync.Apply(accessToken, targets, () => dryRun, result =>
            {
                lock (_lock)
                    _job = _job! with { Results = [.. _job.Results, result] };
            }, lifetime.ApplicationStopping);
        }
        catch (Exception exception)
        {
            error = exception.Message;
            logger.LogError("History sync stopped: {Message}", exception.Message);
        }

        lock (_lock)
            _job = _job! with { Running = false, Error = error };
    }
}
