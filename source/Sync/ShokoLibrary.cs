using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.User;
using Shoko.Abstractions.User.Services;

namespace Shoko.Plugin.AnilistSync.Sync;

/// <summary>The episodes that have an AniList link, and the watched ones that do not.</summary>
public sealed record LibraryEpisodes(IReadOnlyList<LinkedEpisode> Linked, IReadOnlyList<string> Unlinked);

/// <summary>Reads episodes, what the user did with them and their AniList links from Shoko.</summary>
public class ShokoLibrary(IUserDataService userData, IMetadataService metadata)
{
    /// <summary>The source Shoko's AniList plugin registers. Null when that plugin is not loaded.</summary>
    public static MetadataSource? AniList => MetadataSource.TryGet("anilist", out var source) ? source : null;

    public LibraryEpisodes ReadAll(IUser user) => Read(user, metadata.GetAllShokoSeries());

    public LibraryEpisodes ReadSeries(IUser user, IEnumerable<int> seriesIds)
        => Read(user, seriesIds.Distinct().Select(metadata.GetShokoSeriesByID).OfType<IShokoSeries>());

    /// <summary>The AniList entries an episode is linked to, with the episode number in each.</summary>
    public static IReadOnlyList<(int AniListId, int Number)> Links(IShokoEpisode episode)
    {
        var source = AniList ?? throw new InvalidOperationException("Shoko's AniList plugin is not loaded, so there are no AniList links.");
        var targets = new List<(int, int)>();
        foreach (var link in episode.GetMetadataEpisodeCrossReferences(source))
        {
            // A link without a provider ID means "deliberately not on AniList".
            if (link.ProviderID is not { } id || id.EntityType != MetadataEntityType.Episode)
                continue;

            if (LinkResolver.Resolve(id.ID, link.ProviderParentID?.ID, link.EpisodeNumber ?? (link.Provider as IEpisode)?.EpisodeNumber) is { } target)
                targets.Add(target);
        }

        return targets;
    }

    private LibraryEpisodes Read(IUser user, IEnumerable<IShokoSeries> allSeries)
    {
        var data = userData.GetEpisodeUserDataForUser(user).ToDictionary(d => d.EpisodeID);
        var linked = new List<LinkedEpisode>();
        var unlinked = new List<string>();
        foreach (var series in allSeries)
        {
            var seriesRating = userData.GetSeriesUserData(series, user).UserRating;
            foreach (var episode in series.Episodes)
            {
                var own = data.GetValueOrDefault(episode.LocalID);
                var watched = own?.IsWatched == true;
                var links = Links(episode);
                if (links.Count == 0)
                {
                    if (watched)
                        unlinked.Add(Label(episode));
                    continue;
                }

                var label = Label(episode);
                // Shoko keeps the time of the last watch, in UTC.
                DateOnly? watchedOn = watched && own!.LastPlayedAt is { } at ? DateOnly.FromDateTime(at.ToLocalTime()) : null;
                foreach (var (aniListId, number) in links)
                    linked.Add(new(episode.LocalID, label, aniListId, number, watched, watchedOn,
                        episode.Type == EpisodeType.Episode, episode.Videos.Count > 0, seriesRating, own?.UserRating));
            }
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
