namespace Cleanarr.Plex;

public interface IPlexClient
{
    /// <summary>
    ///     Confirms the Plex server's identity and reachability.
    /// </summary>
    /// <remarks>
    ///     The identity endpoint is public. Although the configured token is sent,
    ///     a successful response does not validate that token.
    /// </remarks>
    Task<PlexIdentity> GetIdentityAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     The keys of the server's TV show library sections (<c>library/sections</c>, type <c>show</c>).
    /// </summary>
    Task<IReadOnlyList<string>> GetShowSectionKeysAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     At most two episodes of one library section that Plex returns for a <c>guid</c> filter
    ///     (<c>library/sections/{key}/all?type=4&amp;guid=...</c>). Plex does not document the filter, so a caller must
    ///     check every returned item's GUID and type itself; more than one item means the result is not trustworthy.
    /// </summary>
    /// <param name="sectionKey">A key from <see cref="GetShowSectionKeysAsync" />: digits only.</param>
    /// <param name="episodeGuid">A Plex episode GUID of the form <c>plex://episode/&lt;id&gt;</c>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ArgumentException">The section key or GUID is not of the expected form.</exception>
    Task<IReadOnlyList<PlexEpisodeMatch>> FindEpisodesByGuidAsync(
        string sectionKey,
        string episodeGuid,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     The keys of the server's movie library sections (<c>library/sections</c>, type <c>movie</c>).
    /// </summary>
    Task<IReadOnlyList<string>> GetMovieSectionKeysAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     At most two movies of one library section that Plex returns for a <c>guid</c> filter
    ///     (<c>library/sections/{key}/all?type=1&amp;guid=...</c>). Plex does not document the filter, so a caller must
    ///     check every returned item's GUID and type itself; more than one item means the result is not trustworthy.
    /// </summary>
    /// <param name="sectionKey">A key from <see cref="GetMovieSectionKeysAsync" />: digits only.</param>
    /// <param name="movieGuid">A Plex movie GUID of the form <c>plex://movie/&lt;id&gt;</c>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <exception cref="ArgumentException">The section key or GUID is not of the expected form.</exception>
    Task<IReadOnlyList<PlexMovieMatch>> FindMoviesByGuidAsync(
        string sectionKey,
        string movieGuid,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     A library item's rating key, type and GUIDs (<c>library/metadata/{ratingKey}?includeGuids=1</c>): a show
    ///     for the TV lookup, a movie for the movie lookup.
    /// </summary>
    Task<PlexShowGuids> GetShowGuidsAsync(int ratingKey, CancellationToken cancellationToken = default);
}
