using Microsoft.Extensions.Logging;
using Shoko.Plugin.AnilistSync.AniList;

namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>What happened to one entry of a plan.</summary>
public sealed record SyncResult(PlanItem Item, string Outcome, string? Error = null);

/// <summary>
/// Compares targets with the AniList list and sends what goes up. Live sync and history sync
/// share one lock, so that a read and its write are never mixed with another one.
/// </summary>
public class SyncService(IAniListClient client, ILogger<SyncService> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<PlanItem>> Plan(string accessToken, IReadOnlyList<Target> targets, CancellationToken token)
    {
        var entries = (await client.GetEntries(accessToken, [.. targets.Select(t => t.AniListId)], token)).ToDictionary(e => e.Id);
        return [.. targets.Select(t => Planner.Decide(t, entries.GetValueOrDefault(t.AniListId)))];
    }

    /// <summary>Plans again from AniList's current state, then sends (or, on a dry run, only logs).</summary>
    public async Task<IReadOnlyList<SyncResult>> Apply(string accessToken, IReadOnlyList<Target> targets, Func<bool> dryRun,
        Action<SyncResult>? report, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var results = new List<SyncResult>();
            foreach (var item in await Plan(accessToken, targets, token))
            {
                var result = await ApplyOne(accessToken, item, dryRun(), token);
                results.Add(result);
                report?.Invoke(result);
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SyncResult> ApplyOne(string accessToken, PlanItem item, bool dryRun, CancellationToken token)
    {
        if (item.Action != PlanItem.Update)
        {
            logger.LogInformation("AniList {Id} ({Title}) left alone: {Reason}.", item.AniListId, item.Title, item.Reason);
            return new(item, "skipped");
        }

        if (dryRun)
        {
            logger.LogInformation("[dry run] Would set AniList {Id} ({Title}) from {From} to {Progress}, status {Status}.",
                item.AniListId, item.Title, item.CurrentProgress, item.NewProgress, item.NewStatus);
            return new(item, "dry run");
        }

        try
        {
            await client.SaveProgress(accessToken, item.AniListId, item.NewProgress!.Value, item.NewStatus!, token);
        }
        catch (Exception exception) when (exception is AniListException or HttpRequestException)
        {
            logger.LogError("Could not update AniList {Id} ({Title}): {Message}", item.AniListId, item.Title, exception.Message);
            return new(item, "failed", exception.Message);
        }

        logger.LogInformation("Sent: AniList {Id} ({Title}) from {From} to {Progress}, status {Status}.",
            item.AniListId, item.Title, item.CurrentProgress, item.NewProgress, item.NewStatus);
        return new(item, "sent");
    }
}
