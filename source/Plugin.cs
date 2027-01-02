using Microsoft.Extensions.DependencyInjection;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.Plugin.Models;
using Shoko.Plugin.AnilistSync.AniList;
using Shoko.Plugin.AnilistSync.Sync;

namespace Shoko.Plugin.AnilistSync;

/// <summary>The plugin. Its ID, name and overview are generated from the project file.</summary>
public partial class Plugin : IPlugin<PluginSettings>, IPluginServiceRegistration
{
    public IReadOnlyList<PluginPage> GetPages() =>
    [
        // A new window: AniList refuses to be shown inside a frame.
        new() { Name = "AniList Sync", Url = "/plugin/anilist-sync/", CanEmbed = false },
    ];

    public static void RegisterServices(IServiceCollection serviceCollection, IApplicationPaths applicationPaths)
    {
        serviceCollection.AddHttpClient(AniListClient.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("shoko-anilist-sync");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });
        serviceCollection.AddSingleton<IAniListClient, AniListClient>();
        serviceCollection.AddSingleton<SyncService>();
        serviceCollection.AddSingleton<ShokoLibrary>();
        serviceCollection.AddSingleton<HistoryService>();
        serviceCollection.AddSingleton<OAuthStates>();
        serviceCollection.AddHostedService<LiveSyncService>();
        serviceCollection.AddHostedService<AutoSyncService>();
    }
}
