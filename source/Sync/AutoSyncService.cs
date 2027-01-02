using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.User.Services;

namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>
/// Runs the history sync every hour, when turned on. It covers what live sync does not see:
/// new AniList links, new files to plan and watches that could not be sent.
/// </summary>
public class AutoSyncService(
    HistoryService history,
    IUserService users,
    ConfigurationProvider<PluginSettings> settings,
    ConfigurationProvider<ConnectionSettings> connection,
    ILogger<AutoSyncService> logger) : BackgroundService
{
    // The first run waits for Shoko to finish starting.
    private static readonly TimeSpan _firstRun = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(_firstRun, stoppingToken);
        using var timer = new PeriodicTimer(_interval);
        do
        {
            try
            {
                var account = connection.Load();
                if (settings.Load().AutoSync && account.IsConnected && users.GetUserByID(account.ShokoUserId) is { } user)
                    await history.RunAutomatic(user, account.AccessToken, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Automatic sync failed: {Message}", exception.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
