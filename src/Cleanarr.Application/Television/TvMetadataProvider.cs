using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

public interface ITvMetadataProvider
{
    Task<CachedTvMetadata> GetAsync(
        SeriesIdentity identity,
        TimeSpan freshness,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}

public sealed class TvMetadataProvider(ITmdbClient client, ITvMetadataCache cache) : ITvMetadataProvider
{
    public async Task<CachedTvMetadata> GetAsync(
        SeriesIdentity identity,
        TimeSpan freshness,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var tmdbId = identity.TmdbId;

        if (tmdbId is not > 0)
        {
            if (identity.TvdbId is not > 0)
                throw new InvalidOperationException("No stable TVDb or TMDb TV identifier is available.");

            var matches = await client
                .FindTvByTvdbIdAsync(identity.TvdbId.Value, cancellationToken)
                .ConfigureAwait(false);

            if (matches.Count != 1 || matches[0].Id <= 0)
                throw new InvalidOperationException("TVDb identity did not resolve to exactly one TMDb TV series.");

            tmdbId = matches[0].Id;
        }

        var cached = await cache
            .GetAsync(tmdbId.Value, cancellationToken)
            .ConfigureAwait(false);

        if (cached is not null && cached.FetchedUtc <= now && now - cached.FetchedUtc <= freshness)
        {
            ValidateIdentity(identity, cached);

            return cached;
        }

        var details = await client
            .GetTvDetailsAsync(tmdbId.Value, cancellationToken)
            .ConfigureAwait(false);

        var external = await client
            .GetTvExternalIdsAsync(tmdbId.Value, cancellationToken)
            .ConfigureAwait(false);

        var credits = await client
            .GetTvAggregateCreditsAsync(tmdbId.Value, cancellationToken)
            .ConfigureAwait(false);

        if (details.Id != tmdbId || external.Id != tmdbId || credits.Id != tmdbId)
            throw new InvalidOperationException("TMDb returned conflicting TV identities.");

        var people = details
            .CreatedBy
            .Select(c => new SeriesPersonCredit(c.Id, c.Name, SeriesCreditRole.Creator))
            .Concat(credits.Cast.Select(c => new SeriesPersonCredit(c.Id, c.Name, SeriesCreditRole.Cast)))
            .Concat(credits.Crew.SelectMany(c =>
                c.Jobs.Select(j => new SeriesPersonCredit(c.Id, c.Name, Role(j.Job, c.Department)))))
            .DistinctBy(c => (c.PersonId, c.Role))
            .ToArray();

        var result = new CachedTvMetadata
        {
            TmdbId = tmdbId.Value,
            TvdbId = external.TvdbId,
            ImdbId = external.ImdbId,
            AudienceRating = details.VoteAverage is { } average
                ? (double)average
                : null,
            AudienceVotes = details.VoteCount,
            FetchedUtc = now,
            Credits = people,
            Companies = details
                .ProductionCompanies
                .Select(c => new SeriesCompany(c.Id, c.Name))
                .ToArray(),
        };

        ValidateIdentity(identity, result);

        await cache
            .SaveAsync(result, cancellationToken)
            .ConfigureAwait(false);

        return result;
    }

    private static void ValidateIdentity(SeriesIdentity identity, CachedTvMetadata metadata)
    {
        if ((identity.TvdbId is > 0 && identity.TvdbId != metadata.TvdbId) ||
            (identity.TmdbId is > 0 && identity.TmdbId != metadata.TmdbId) ||
            (!string.IsNullOrWhiteSpace(identity.ImdbId) &&
             !string.Equals(identity.ImdbId, metadata.ImdbId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                "Stable Sonarr and TMDb TV identifiers disagree or cannot be cross-checked.");
    }

    private static SeriesCreditRole Role(string job, string? department) =>
        job.Equals("Director", StringComparison.OrdinalIgnoreCase)
            ? SeriesCreditRole.Director
            : department?.Equals("Writing", StringComparison.OrdinalIgnoreCase) == true ||
              job.Contains("Writer", StringComparison.OrdinalIgnoreCase) ||
              job.Equals("Screenplay", StringComparison.OrdinalIgnoreCase) ||
              job.Equals("Story", StringComparison.OrdinalIgnoreCase)
                ? SeriesCreditRole.Writer
                : SeriesCreditRole.OtherCrew;
}
