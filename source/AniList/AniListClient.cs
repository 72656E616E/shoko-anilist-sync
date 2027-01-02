using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Shoko.Plugin.AnilistSync.Sync;

namespace Shoko.Plugin.AnilistSync.AniList;

public sealed record AniListToken(string AccessToken, TimeSpan ExpiresIn);

public class AniListException(string message) : Exception(message);

public interface IAniListClient
{
    Task<AniListToken> ExchangeCode(string clientId, string clientSecret, string redirectUri, string code, CancellationToken token);
    Task<string> GetViewerName(string accessToken, CancellationToken token);
    Task<IReadOnlyList<AniListEntry>> GetEntries(string accessToken, IReadOnlyList<int> ids, CancellationToken token);
    Task Save(string accessToken, PlanItem item, CancellationToken token);
}

/// <summary>The few AniList calls the plugin needs. It never writes a token or a secret to a message.</summary>
public class AniListClient(IHttpClientFactory httpClientFactory) : IAniListClient
{
    public const string HttpClientName = "Shoko.Plugin.AnilistSync";
    public const string AuthorizeUrl = "https://anilist.co/api/v2/oauth/authorize";
    private const string TokenUrl = "https://anilist.co/api/v2/oauth/token";
    private const string GraphQLUrl = "https://graphql.anilist.co";
    private const int PageSize = 50;
    private const int Attempts = 4;

    // AniList allows as few as 30 requests a minute, shared with everything else on this
    // address, Shoko's own AniList plugin included. Use at most half of it.
    private static readonly TimeSpan _minimumGap = TimeSpan.FromSeconds(4);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _next = DateTime.MinValue;

    public async Task<AniListToken> ExchangeCode(string clientId, string clientSecret, string redirectUri, string code, CancellationToken token)
    {
        var body = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["redirect_uri"] = redirectUri,
            ["code"] = code,
        };
        var json = await Send(() => new(HttpMethod.Post, TokenUrl) { Content = JsonContent.Create(body) }, token);
        if (!json.TryGetProperty("access_token", out var access) || access.GetString() is not { Length: > 0 } value)
            throw new AniListException("AniList sent no access token.");

        var seconds = json.TryGetProperty("expires_in", out var expires) ? expires.GetInt64() : 0;
        return new(value, TimeSpan.FromSeconds(seconds));
    }

    public async Task<string> GetViewerName(string accessToken, CancellationToken token)
    {
        var data = await Query(accessToken, "query { Viewer { name } }", new { }, token);
        return data.GetProperty("Viewer").GetProperty("name").GetString() ?? string.Empty;
    }

    public async Task<IReadOnlyList<AniListEntry>> GetEntries(string accessToken, IReadOnlyList<int> ids, CancellationToken token)
    {
        const string query = """
            query ($ids: [Int]) {
              Page(perPage: 50) {
                media(id_in: $ids, type: ANIME) {
                  id title { romaji } episodes
                  mediaListEntry { status progress score(format: POINT_100) startedAt { year } completedAt { year } }
                }
              }
            }
            """;
        var entries = new List<AniListEntry>();
        foreach (var chunk in ids.Chunk(PageSize))
        {
            var data = await Query(accessToken, query, new { ids = chunk }, token);
            entries.AddRange(data.GetProperty("Page").GetProperty("media").EnumerateArray().Select(ReadEntry));
        }

        return entries;
    }

    public async Task Save(string accessToken, PlanItem item, CancellationToken token)
    {
        const string mutation = """
            mutation ($id: Int, $status: MediaListStatus, $progress: Int, $score: Int, $start: FuzzyDateInput, $end: FuzzyDateInput) {
              SaveMediaListEntry(mediaId: $id, status: $status, progress: $progress, scoreRaw: $score,
                                 startedAt: $start, completedAt: $end) { id }
            }
            """;
        await Query(accessToken, mutation, Variables(item), token);
    }

    // A variable that is left out leaves the field alone. A null one would clear it.
    internal static Dictionary<string, object> Variables(PlanItem item)
    {
        var variables = new Dictionary<string, object> { ["id"] = item.AniListId };
        if (item.NewStatus is { } status)
            variables["status"] = status;
        if (item.NewProgress is { } progress)
            variables["progress"] = progress;
        if (item.NewScore is { } score)
            variables["score"] = score;
        if (item.StartDate is { } start)
            variables["start"] = new { year = start.Year, month = start.Month, day = start.Day };
        if (item.EndDate is { } end)
            variables["end"] = new { year = end.Year, month = end.Month, day = end.Day };
        return variables;
    }

    internal static AniListEntry ReadEntry(JsonElement media)
    {
        var id = media.GetProperty("id").GetInt32();
        var title = media.GetProperty("title").GetProperty("romaji").GetString() ?? $"AniList {id}";
        var episodes = media.GetProperty("episodes") is { ValueKind: JsonValueKind.Number } count ? count.GetInt32() : (int?)null;
        var list = media.GetProperty("mediaListEntry");
        if (list.ValueKind != JsonValueKind.Object)
            return new(id, title, episodes, null, 0);

        static bool Dated(JsonElement entry, string name)
            => entry.TryGetProperty(name, out var date) && date.ValueKind == JsonValueKind.Object
                && date.GetProperty("year").ValueKind == JsonValueKind.Number;

        var score = list.TryGetProperty("score", out var value) && value.ValueKind == JsonValueKind.Number ? (int)value.GetDouble() : 0;
        return new(id, title, episodes, list.GetProperty("status").GetString(), list.GetProperty("progress").GetInt32(),
            score, Dated(list, "startedAt"), Dated(list, "completedAt"));
    }

    private async Task<JsonElement> Query(string accessToken, string query, object variables, CancellationToken token)
    {
        var json = await Send(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, GraphQLUrl) { Content = JsonContent.Create(new { query, variables }) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            return request;
        }, token);
        return json.GetProperty("data");
    }

    private async Task<JsonElement> Send(Func<HttpRequestMessage> create, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);
            for (var attempt = 1; ; attempt++)
            {
                if (_next - DateTime.UtcNow is var wait && wait > TimeSpan.Zero)
                    await Task.Delay(wait, token);

                using var request = create();
                using var response = await client.SendAsync(request, token);
                _next = DateTime.UtcNow + _minimumGap;
                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < Attempts)
                {
                    _next = DateTime.UtcNow + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60));
                    continue;
                }

                var text = await response.Content.ReadAsStringAsync(token);
                if (!response.IsSuccessStatusCode)
                    throw new AniListException($"AniList answered {(int)response.StatusCode}: {ErrorMessage(text)}");

                using var document = JsonDocument.Parse(text);
                return document.RootElement.Clone();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // Only AniList's own error messages are passed on, never a whole body.
    private static string ErrorMessage(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.TryGetProperty("errors", out var errors))
                return string.Join("; ", errors.EnumerateArray().Select(e => e.GetProperty("message").GetString()));
            if (root.TryGetProperty("message", out var message) || root.TryGetProperty("error", out message))
                return message.GetString() ?? "no message";
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
        }

        return "no message";
    }
}
