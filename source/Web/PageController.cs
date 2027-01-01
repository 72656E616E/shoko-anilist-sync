using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Plugin.AnilistSync.AniList;
using Shoko.Plugin.AnilistSync.Sync;

namespace Shoko.Plugin.AnilistSync.Web;

/// <summary>The page and AniList's redirect. Both are anonymous: the page holds no data, and the redirect needs a state.</summary>
[ApiController]
[AllowAnonymous]
[Route("plugin/anilist-sync")]
public class AnilistSyncPageController(
    ConfigurationProvider<PluginSettings> settings,
    ConfigurationProvider<ConnectionSettings> connection,
    IAniListClient client,
    OAuthStates states,
    ILogger<AnilistSyncPageController> logger) : ControllerBase
{
    [HttpGet("")]
    public IActionResult Page()
    {
        using var stream = typeof(AnilistSyncPageController).Assembly.GetManifestResourceStream("AnilistSync.page.html")!;
        using var reader = new StreamReader(stream);
        return Content(reader.ReadToEnd(), "text/html; charset=utf-8");
    }

    [HttpGet("oauth/callback")]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery] string? state, CancellationToken token)
    {
        if (states.Take(state) is not { } pending || string.IsNullOrEmpty(code))
            return Result("The connection was not completed. Start again from the plugin's page.", 400);

        var current = settings.Load();
        try
        {
            var access = await client.ExchangeCode(current.ClientId, current.ClientSecret, pending.RedirectUri, code, token);
            var name = await client.GetViewerName(access.AccessToken, token);
            connection.Save(new ConnectionSettings
            {
                AccessToken = access.AccessToken,
                ExpiresAt = access.ExpiresIn > TimeSpan.Zero ? DateTime.UtcNow + access.ExpiresIn : null,
                AniListUserName = name,
                ShokoUserId = pending.ShokoUserId,
            });
            logger.LogInformation("Connected to AniList as {Name}.", name);
            return Result($"Connected to AniList as {name}. You can close this window and reload the plugin's page.", 200);
        }
        catch (Exception exception) when (exception is AniListException or HttpRequestException)
        {
            logger.LogError("Could not connect to AniList: {Message}", exception.Message);
            return Result($"AniList did not accept the connection: {exception.Message}", 400);
        }
    }

    private static ContentResult Result(string message, int status) => new()
    {
        Content = $"<!doctype html><meta charset=\"utf-8\"><title>AniList Sync</title><p>{WebUtility.HtmlEncode(message)}</p><p><a href=\"/plugin/anilist-sync/\">Back to AniList Sync</a></p>",
        ContentType = "text/html; charset=utf-8",
        StatusCode = status,
    };
}
