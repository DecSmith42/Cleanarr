using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

/// <summary>
///     Resolves a Plex show's stable identifiers to a Sonarr series. Shared by TV watch aggregation and the season watch
///     recheck at deletion (design 06 O5), so both resolve a show key by the same rules.
/// </summary>
internal static class TvShowAncestry
{
    public static StableIds ParseIds(TautulliShowMetadata metadata) =>
        ParseIds(metadata.Guids.Append(metadata.Guid));

    public static StableIds ParseIds(IEnumerable<string?> guids)
    {
        HashSet<int> tvdb = [], tmdb = [];
        HashSet<string> imdb = new(StringComparer.OrdinalIgnoreCase);

        foreach (var guid in guids)
        {
            if (string.IsNullOrWhiteSpace(guid))
                continue;

            var clean = guid
                .Split('?')[0]
                .Trim();

            var match = Regex.Match(clean,
                @"(?:^|\.)(tvdb|thetvdb|tmdb|themoviedb|imdb)://([^/]+)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));

            if (!match.Success)
                continue;

            var source = match
                .Groups[1]
                .Value
                .ToLowerInvariant();

            var value = match.Groups[2].Value;

            if (source == "imdb" &&
                Regex.IsMatch(value, @"^tt[0-9]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            {
                imdb.Add(value);
            }
            else if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
            {
                if (source is "tvdb" or "thetvdb")
                    tvdb.Add(id);

                if (source is "tmdb" or "themoviedb")
                    tmdb.Add(id);
            }
        }

        return new(tvdb, tmdb, imdb);
    }

    /// <summary>
    ///     The one series the identifiers name, or null. <paramref name="bounded" /> receives every series the show could
    ///     still be; <paramref name="safelyOutsideLibrary" /> is true only when the identifiers prove the show is none of
    ///     <paramref name="series" />.
    /// </summary>
    public static int? Resolve(
        IReadOnlyList<SeriesScoringInput> series,
        StableIds ids,
        List<int> bounded,
        out bool safelyOutsideLibrary)
    {
        safelyOutsideLibrary = false;

        if (!ids.HasStableIdentifier)
            return null;

        var candidates = series
            .Where(s => MatchesStable(s.Identity, ids))
            .ToArray();

        bounded.AddRange(series
            .Where(s => MatchesAny(s.Identity, ids) || !HasComparableIdentifier(s.Identity, ids))
            .Select(s => s.Identity.SonarrId));

        if (candidates.Length == 0 && bounded.Count == 0)
            safelyOutsideLibrary = true;
        else if (candidates.Length == 1 && Consistent(candidates[0].Identity, ids))
            return candidates[0].Identity.SonarrId;

        return null;
    }

    /// <summary>
    ///     Every series the identifiers could name, for identifiers that conflict and resolve nothing: those any of them
    ///     names, and, as in <see cref="Resolve" />, those with no identifier of a kind named to compare.
    /// </summary>
    public static IEnumerable<int> PossiblyNamedBy(IReadOnlyList<SeriesScoringInput> series, StableIds ids) =>
        series
            .Where(s => MatchesAny(s.Identity, ids) || !HasComparableIdentifier(s.Identity, ids))
            .Select(s => s.Identity.SonarrId);

    /// <summary>
    ///     A title reduced to lower-case ASCII letters and digits. Titles only bound which series unresolved history
    ///     could belong to; they never resolve a show.
    /// </summary>
    public static string NormalizeTitle(string? title) =>
        string.IsNullOrWhiteSpace(title)
            ? string.Empty
            : Regex
                .Replace(title, @"[^a-zA-Z0-9]", string.Empty, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
                .ToLowerInvariant();

    private static bool MatchesStable(SeriesIdentity identity, StableIds ids) =>
        (ids.Tvdb.Count == 1 && identity.TvdbId is { } tvdb && ids.Tvdb.Contains(tvdb)) ||
        (ids.Tmdb.Count == 1 && identity.TmdbId is { } tmdb && ids.Tmdb.Contains(tmdb)) ||
        (ids.Imdb.Count == 1 && identity.ImdbId is { } imdb && ids.Imdb.Contains(imdb));

    private static bool MatchesAny(SeriesIdentity identity, StableIds ids) =>
        (identity.TvdbId is { } tvdb && ids.Tvdb.Contains(tvdb)) ||
        (identity.TmdbId is { } tmdb && ids.Tmdb.Contains(tmdb)) ||
        (identity.ImdbId is { } imdb && ids.Imdb.Contains(imdb));

    private static bool HasComparableIdentifier(SeriesIdentity identity, StableIds ids) =>
        (ids.Tvdb.Count > 0 && identity.TvdbId is > 0) ||
        (ids.Tmdb.Count > 0 && identity.TmdbId is > 0) ||
        (ids.Imdb.Count > 0 && !string.IsNullOrWhiteSpace(identity.ImdbId));

    private static bool Consistent(SeriesIdentity identity, StableIds ids) =>
        (identity.TvdbId is null ||
         ids.Tvdb.Count == 0 ||
         (ids.Tvdb.Count == 1 && ids.Tvdb.Contains(identity.TvdbId.Value))) &&
        (identity.TmdbId is null ||
         ids.Tmdb.Count == 0 ||
         (ids.Tmdb.Count == 1 && ids.Tmdb.Contains(identity.TmdbId.Value))) &&
        (identity.ImdbId is null || ids.Imdb.Count == 0 || (ids.Imdb.Count == 1 && ids.Imdb.Contains(identity.ImdbId)));

    internal sealed record StableIds(IReadOnlySet<int> Tvdb, IReadOnlySet<int> Tmdb, IReadOnlySet<string> Imdb)
    {
        public bool HasStableIdentifier => Tvdb.Count == 1 || Tmdb.Count == 1 || Imdb.Count == 1;

        /// <summary>Whether any identifier was named, including conflicting ones (two of one kind).</summary>
        public bool HasAnyIdentifier => Tvdb.Count > 0 || Tmdb.Count > 0 || Imdb.Count > 0;

        /// <summary>Whether any kind of identifier was named more than once.</summary>
        public bool HasConflict => Tvdb.Count > 1 || Tmdb.Count > 1 || Imdb.Count > 1;
    }
}
