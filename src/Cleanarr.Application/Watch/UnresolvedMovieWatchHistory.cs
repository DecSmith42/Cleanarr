using System.Text;

namespace Cleanarr.Application.Watch;

/// <summary>
///     Tautulli movie history that could not be correlated to a stable identity, described only by what the
///     history row itself reports: its title, year, and any TMDb/IMDb identifiers embedded in a legacy-agent
///     Plex GUID. Its plays cannot be attributed to a single movie, so every library movie it could belong to
///     (see <see cref="CouldBelongTo" />) has unknown watch activity rather than zero plays.
/// </summary>
public sealed record UnresolvedMovieWatchHistory
{
    private readonly string _normalizedTitle = string.Empty;

    public string? Title
    {
        get;

        init
        {
            field = value;
            _normalizedTitle = NormalizeTitle(value);
        }
    }

    public int? Year { get; init; }

    public int? TmdbId { get; init; }

    public string? ImdbId { get; init; }

    /// <summary>
    ///     Whether this history could be a library movie's plays. A TMDb ID decides it outright. An IMDb ID decides
    ///     it when the movie's own IMDb ID is known. Otherwise any of <paramref name="titles" /> matching the
    ///     history title, ignoring case, punctuation, and diacritics, within a year either way (Plex and Radarr
    ///     years can differ by one), is a possible match. A row with no usable title or year could match any movie,
    ///     so the missing part never rules a movie out.
    /// </summary>
    public bool CouldBelongTo(MovieIdentity identity, IEnumerable<string?> titles, int year)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(titles);

        if (TmdbId is { } tmdbId)
            return tmdbId == identity.TmdbId;

        if (ImdbId is not null && identity.ImdbId is not null)
            return string.Equals(ImdbId, identity.ImdbId, StringComparison.OrdinalIgnoreCase);

        if (Year is { } historyYear && year > 0 && Math.Abs(historyYear - year) > 1)
            return false;

        return _normalizedTitle.Length == 0 || titles.Any(title => NormalizeTitle(title) == _normalizedTitle);
    }

    private static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;

        var builder = new StringBuilder(title.Length);

        // Decomposing first splits accented letters into a base letter and a combining mark; only the letter is kept.
        foreach (var character in title.Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(character))
                builder.Append(char.ToLowerInvariant(character));

        return builder.ToString();
    }
}
