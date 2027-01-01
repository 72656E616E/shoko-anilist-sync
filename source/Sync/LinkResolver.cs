using System.Globalization;

namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>Turns the IDs of a Shoko episode link into an AniList entry and episode number.</summary>
public static class LinkResolver
{
    // AniList has no episode IDs. Shoko's AniList plugin makes one: (anime ID << 12) | episode number.
    private const int EpisodeBits = 12;

    /// <param name="episodeId">The ID of the linked AniList episode.</param>
    /// <param name="seriesId">The ID of its AniList entry, when the link has it.</param>
    /// <param name="episodeNumber">The episode number, when the link or the cached episode has it.</param>
    public static (int AniListId, int Number)? Resolve(string? episodeId, string? seriesId, int? episodeNumber)
    {
        var packed = Parse(episodeId);
        var aniListId = Parse(seriesId) ?? packed >> EpisodeBits;
        var number = episodeNumber ?? packed & ((1 << EpisodeBits) - 1);
        return aniListId is > 0 && number is > 0 ? (aniListId.Value, number.Value) : null;
    }

    private static int? Parse(string? id)
        => int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;
}
