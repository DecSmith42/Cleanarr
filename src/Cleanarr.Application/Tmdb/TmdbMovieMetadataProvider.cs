namespace Cleanarr.Application.Tmdb;

/// <summary>
///     Fetches a movie's TMDb credits and details and maps them into application-owned
///     <see cref="MovieCredits" />, used only for person/company allowlist protection. Crew jobs are mapped
///     to <see cref="CreditRole.Director" />/<see cref="CreditRole.Writer" /> where recognised and
///     <see cref="CreditRole.OtherCrew" /> otherwise; cast are <see cref="CreditRole.Cast" />. Successful
///     results are persisted per TMDb movie ID and reused until the configured freshness window expires.
///     In-flight lookups are also deduplicated for the provider's lifetime. Failed lookups are not cached,
///     so a later attempt can retry a transient failure.
/// </summary>
public sealed class TmdbMovieMetadataProvider(
    ITmdbClient client,
    ITmdbMovieMetadataCache cache,
    IClock clock,
    TimeSpan freshnessThreshold,
    ILogger<TmdbMovieMetadataProvider> logger
) : ITmdbMovieMetadataProvider
{
    private static readonly HashSet<string> WriterJobs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Writer",
        "Screenplay",
        "Story",
        "Author",
        "Novel",
        "Screenstory",
    };

    private readonly ConcurrentDictionary<int, Task<MovieCredits>> _cache = new();

    public async Task<MovieCredits> GetCreditsAsync(int tmdbMovieId, CancellationToken cancellationToken = default)
    {
        if (tmdbMovieId <= 0)
            throw new ArgumentOutOfRangeException(nameof(tmdbMovieId), tmdbMovieId, "TMDb movie ID must be positive.");

        var lookup = _cache.GetOrAdd(tmdbMovieId, id => FetchAsync(id, cancellationToken));

        try
        {
            return await lookup.ConfigureAwait(false);
        }
        catch
        {
            _cache.TryRemove(new(tmdbMovieId, lookup));

            throw;
        }
    }

    private async Task<MovieCredits> FetchAsync(int tmdbMovieId, CancellationToken cancellationToken)
    {
        var cached = await cache
            .TryGetAsync(tmdbMovieId, cancellationToken)
            .ConfigureAwait(false);

        if (cached is not null && cached.CachedUtc >= clock.UtcNow - freshnessThreshold)
        {
            logger.LogInformation("TMDb metadata cache hit for movie ID {TmdbMovieId}; cached at {CachedUtc}.",
                tmdbMovieId,
                cached.CachedUtc);

            return cached.Credits;
        }

        if (cached is null)
            logger.LogInformation("TMDb metadata cache miss for movie ID {TmdbMovieId}; no cached entry exists.",
                tmdbMovieId);
        else
            logger.LogInformation(
                "TMDb metadata cache miss for movie ID {TmdbMovieId}; entry cached at {CachedUtc} is stale.",
                tmdbMovieId,
                cached.CachedUtc);

        var creditsTask = client.GetMovieCreditsAsync(tmdbMovieId, cancellationToken);
        var detailsTask = client.GetMovieDetailsAsync(tmdbMovieId, cancellationToken);

        var credits = await creditsTask.ConfigureAwait(false);
        var details = await detailsTask.ConfigureAwait(false);

        var mapped = MapCredits(credits, details);

        await cache
            .SaveAsync(new()
                {
                    TmdbMovieId = tmdbMovieId,
                    Credits = mapped,
                    CachedUtc = clock.UtcNow,
                },
                cancellationToken)
            .ConfigureAwait(false);

        return mapped;
    }

    private static MovieCredits MapCredits(TmdbMovieCredits credits, TmdbMovieDetails details)
    {
        var people = new List<MoviePersonCredit>();
        var seen = new HashSet<(int, CreditRole)>();

        foreach (var cast in credits.Cast.OrderBy(member => member.Order))
            if (cast.Id > 0 && seen.Add((cast.Id, CreditRole.Cast)))
                people.Add(new()
                {
                    TmdbPersonId = cast.Id,
                    DisplayName = GetDisplayName(cast.Name, cast.Id),
                    Role = CreditRole.Cast,
                });

        foreach (var crew in credits.Crew)
        {
            if (crew.Id <= 0)
                continue;

            var role = MapCrewRole(crew);

            if (seen.Add((crew.Id, role)))
                people.Add(new()
                {
                    TmdbPersonId = crew.Id,
                    DisplayName = GetDisplayName(crew.Name, crew.Id),
                    Role = role,
                });
        }

        var companyIds = details
            .ProductionCompanies
            .Where(c => c.Id > 0)
            .Select(c => c.Id)
            .Distinct()
            .ToList();

        return new()
        {
            People = people,
            ProductionCompanyTmdbIds = companyIds,
        };
    }

    private static CreditRole MapCrewRole(TmdbCrewMember crew)
    {
        if (string.Equals(crew.Job, "Director", StringComparison.OrdinalIgnoreCase))
            return CreditRole.Director;

        if (string.Equals(crew.Department, "Writing", StringComparison.OrdinalIgnoreCase) ||
            (crew.Job is not null && WriterJobs.Contains(crew.Job)))
            return CreditRole.Writer;

        return CreditRole.OtherCrew;
    }

    private static string GetDisplayName(string? name, int tmdbPersonId) =>
        !string.IsNullOrWhiteSpace(name)
            ? name.Trim()
            : $"TMDb person #{tmdbPersonId}";
}
