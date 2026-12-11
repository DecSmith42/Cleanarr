namespace Cleanarr.Plex;

/// <summary>An episode a Plex library listing returned for a GUID filter, reduced to what identifies its show.</summary>
/// <param name="Guid">The episode's Plex GUID, as Plex returned it.</param>
/// <param name="Type">The item type Plex returned, <c>episode</c> for an episode.</param>
/// <param name="GrandparentRatingKey">The current rating key of the episode's show, or null when Plex gave none.</param>
public sealed record PlexEpisodeMatch(string? Guid, string? Type, int? GrandparentRatingKey);

/// <summary>A Plex show's current identity and the external GUIDs Plex holds for it.</summary>
/// <param name="RatingKey">The show's rating key, as Plex returned it.</param>
/// <param name="Type">The item type Plex returned, <c>show</c> for a show.</param>
/// <param name="Guids">The show's GUIDs: its own <c>guid</c> and each <c>Guid</c> entry, such as <c>tvdb://</c>.</param>
public sealed record PlexShowGuids(int RatingKey, string? Type, IReadOnlyList<string> Guids);

/// <summary>A movie a Plex library listing returned for a GUID filter.</summary>
/// <param name="Guid">The movie's Plex GUID, as Plex returned it.</param>
/// <param name="Type">The item type Plex returned, <c>movie</c> for a movie.</param>
/// <param name="RatingKey">The movie's current rating key, or null when Plex gave none.</param>
public sealed record PlexMovieMatch(string? Guid, string? Type, int? RatingKey);
