using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.User;
using Shoko.Abstractions.User.Services;
using Shoko.Plugin.AnilistSync.AniList;
using Shoko.Plugin.AnilistSync.Sync;

namespace Shoko.Plugin.AnilistSync.Web;

public sealed record SettingsRequest(string? ClientId, string? ClientSecret, bool? DryRun, bool? LiveSync, bool? PlanUnstarted, bool? SendScores, bool? AutoSync, int? AutoSyncMinutes);

public sealed record ConnectRequest(string? Origin);

public sealed record SendRequest(Guid PreviewId);

/// <summary>What the plugin's page calls. Administrators only. Secrets go in, never out.</summary>
[ApiController]
[Authorize("admin")]
[Route("api/plugin/anilist-sync")]
public class AnilistSyncApiController(
    ConfigurationProvider<PluginSettings> settings,
    ConfigurationProvider<ConnectionSettings> connection,
    IUserService users,
    HistoryService history,
    OAuthStates states) : ControllerBase
{
    // The server's own JSON settings would turn names and values into something the page does not expect.
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    internal const string CallbackPath = "/plugin/anilist-sync/oauth/callback";

    [HttpGet("status")]
    public IActionResult Status()
    {
        var current = settings.Load();
        var account = connection.Load();
        return Reply(new
        {
            current.ClientId,
            HasClientSecret = current.ClientSecret.Length > 0,
            current.DryRun,
            current.LiveSync,
            current.AutoSync,
            current.AutoSyncMinutes,
            current.PlanUnstarted,
            current.SendScores,
            Connected = account.IsConnected,
            account.AniListUserName,
            ShokoUserName = account.IsConnected ? users.GetUserByID(account.ShokoUserId)?.Username : null,
            account.ExpiresAt,
            AniListLinksAvailable = ShokoLibrary.AniList is not null,
        });
    }

    [HttpPost("settings")]
    public IActionResult SaveSettings([FromBody] SettingsRequest request)
    {
        var copy = settings.Load(copy: true);
        if (request.ClientId is not null)
            copy.ClientId = request.ClientId.Trim();
        // An empty secret field means "keep the one you have".
        if (!string.IsNullOrWhiteSpace(request.ClientSecret))
            copy.ClientSecret = request.ClientSecret.Trim();
        copy.DryRun = request.DryRun ?? copy.DryRun;
        copy.LiveSync = request.LiveSync ?? copy.LiveSync;
        copy.AutoSync = request.AutoSync ?? copy.AutoSync;
        if (request.AutoSyncMinutes is { } minutes && AutoSyncService.Intervals.Contains(minutes))
            copy.AutoSyncMinutes = minutes;
        copy.PlanUnstarted = request.PlanUnstarted ?? copy.PlanUnstarted;
        copy.SendScores = request.SendScores ?? copy.SendScores;
        settings.Save(copy);
        return Status();
    }

    [HttpPost("connect")]
    public IActionResult Connect([FromBody] ConnectRequest request)
    {
        var current = settings.Load();
        if (current.ClientId.Length == 0 || current.ClientSecret.Length == 0)
            return Fail("Save the client ID and client secret first.");
        if (!Uri.TryCreate(request.Origin, UriKind.Absolute, out var origin) || origin.Scheme is not ("http" or "https"))
            return Fail("The page address is not valid.");
        if (CurrentUser() is not { } user)
            return Unauthorized();

        var redirectUri = origin.GetLeftPart(UriPartial.Authority) + CallbackPath;
        var state = states.Create(user.LocalID, redirectUri);
        var url = $"{AniListClient.AuthorizeUrl}?client_id={Uri.EscapeDataString(current.ClientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&response_type=code&state={state}";
        return Reply(new { Url = url });
    }

    [HttpPost("disconnect")]
    public IActionResult Disconnect()
    {
        connection.Save(new ConnectionSettings());
        return Status();
    }

    [HttpPost("history/preview")]
    public async Task<IActionResult> Preview(CancellationToken token)
    {
        var account = connection.Load();
        if (!account.IsConnected || users.GetUserByID(account.ShokoUserId) is not { } user)
            return Fail("Connect AniList first.");

        try
        {
            return Reply(await history.CreatePreview(user, account.AccessToken, token));
        }
        catch (Exception exception) when (exception is AniListException or HttpRequestException or InvalidOperationException)
        {
            return Fail(exception.Message);
        }
    }

    [HttpPost("history/send")]
    public IActionResult Send([FromBody] SendRequest request)
    {
        var account = connection.Load();
        if (!account.IsConnected || !history.Send(request.PreviewId, account.ShokoUserId, account.AccessToken))
            return Fail("That preview is no longer current, or a send is still running. Make a new preview.");
        return Reply(history.Job);
    }

    [HttpGet("history/job")]
    public IActionResult Job() => Reply(history.Job);

    private IUser? CurrentUser() => users.GetUserFromHttpContext(HttpContext);

    private ContentResult Reply(object? value) => Content(JsonSerializer.Serialize(value, _json), "application/json");

    private ContentResult Fail(string message)
    {
        var result = Reply(new { Error = message });
        result.StatusCode = 400;
        return result;
    }
}
