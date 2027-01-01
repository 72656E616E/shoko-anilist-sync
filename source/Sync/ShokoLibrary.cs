using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.User;
using Shoko.Abstractions.User.Services;

namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>The watched episodes that have an AniList link, and the ones that do not.</summary>
public sealed record WatchedEpisodes(IReadOnlyList<LinkedEpisode> Linked, IReadOnlyList<string> Unlinked);

/// <summary>Reads watched episodes and their AniList links from Shoko.</summary>
public class ShokoLibrary(IUserDataService userData)
{
    /// <summary>The source Shoko's AniList plugin registers. Null when that plugin is not loaded.</summary>
    public static MetadataSource? AniList => MetadataSource.TryGet("anilist", out var source) ? source : null;

    public WatchedEpisodes ReadHistory(IUser user)
        => Read(userData.GetEpisodeUserDataForUser(user)
            .Where(data => data.IsWatched)
            .Select(data => data.Episode)
            .OfType<IShokoEpisode>());

    public static WatchedEpisodes Read(IEnumerable<IShokoEpisode> episodes)
    {
        var source = AniList ?? throw new InvalidOperationException("Shoko's AniList plugin is not loaded, so there are no AniList links.");
        var linked = new List<LinkedEpisode>();
        var unlinked = new List<string>();
        foreach (var episode in episodes)
        {
            var label = Label(episode);
            var found = false;
            foreach (var link in episode.GetMetadataEpisodeCrossReferences(source))
            {
                // A link without a provider ID means "deliberately not on AniList".
                if (link.ProviderID is not { } id || id.EntityType != MetadataEntityType.Episode)
                    continue;

                if (LinkResolver.Resolve(id.ID, link.ProviderParentID?.ID, link.EpisodeNumber ?? (link.Provider as IEpisode)?.EpisodeNumber) is not { } target)
                    continue;

                linked.Add(new(episode.LocalID, label, target.AniListId, target.Number));
                found = true;
            }

            if (!found)
                unlinked.Add(label);
        }

        unlinked.Sort(StringComparer.OrdinalIgnoreCase);
        return new(linked, unlinked);
    }

    private static string Label(IShokoEpisode episode)
    {
        var prefix = episode.Type switch
        {
            EpisodeType.Episode => "E",
            EpisodeType.Special => "S",
            EpisodeType.Credits => "C",
            EpisodeType.Trailer => "T",
            EpisodeType.Parody => "P",
            _ => "O",
        };
        return $"{episode.Series?.Title} {prefix}{episode.EpisodeNumber} \"{episode.Title}\"";
    }
}
