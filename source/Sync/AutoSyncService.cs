using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.User.Services;

namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>
/// Runs the history sync on the chosen schedule, when turned on. It covers what live sync does
/// not see: new AniList links, new files to plan and watches that could not be sent.
/// </summary>
public class AutoSyncService(
    HistoryService history,
    IUserService users,
    ConfigurationProvider<PluginSettings> settings,
    ConfigurationProvider<ConnectionSettings> connection,
    ILogger<AutoSyncService> logger) : BackgroundService
{
    /// <summary>The intervals the page offers, in minutes.</summary>
    public static readonly IReadOnlyList<int> Intervals = [10, 60, 1440, 10080];

    // The first check waits for Shoko to finish starting. Later ones pick up a changed setting.
    private static readonly TimeSpan _firstCheck = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _checkEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _retryAfter = TimeSpan.FromMinutes(10);

    /// <summary>A failed run is tried again after ten minutes, not after a whole interval.</summary>
    internal static bool IsDue(DateTime now, DateTime? lastRun, DateTime? lastAttempt, int minutes)
        => (lastRun is null || now - lastRun >= TimeSpan.FromMinutes(Intervals.Contains(minutes) ? minutes : 60))
            && (lastAttempt is null || now - lastAttempt >= _retryAfter);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(_firstCheck, stoppingToken);
        DateTime? lastAttempt = null;
        using var timer = new PeriodicTimer(_checkEvery);
        do
        {
            try
            {
                var current = settings.Load();
                var account = connection.Load();
                if (current.AutoSync && account.IsConnected
                    && IsDue(DateTime.UtcNow, account.LastAutoSync, lastAttempt, current.AutoSyncMinutes)
                    && users.GetUserByID(account.ShokoUserId) is { } user)
                {
                    var started = DateTime.UtcNow;
                    lastAttempt = started;
                    await history.RunAutomatic(user, account.AccessToken, stoppingToken);
                    // Loaded again: the account may have changed while the sync ran.
                    var copy = connection.Load(copy: true);
                    if (copy.IsConnected)
                    {
                        copy.LastAutoSync = started;
                        connection.Save(copy);
                    }

                    lastAttempt = null;
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Automatic sync failed: {Message}", exception.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
