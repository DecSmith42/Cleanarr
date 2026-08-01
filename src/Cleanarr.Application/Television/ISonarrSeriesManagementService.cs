using Cleanarr.Sonarr;

namespace Cleanarr.Application.Television;

public interface ISonarrSeriesManagementService
{
    Task DeleteSeriesAsync(int sonarrId, int? tvdbId, int? tmdbId, CancellationToken cancellationToken = default);
}

public sealed class SonarrSeriesManagementService(ISonarrClient client) : ISonarrSeriesManagementService
{
    public async Task DeleteSeriesAsync(
        int sonarrId,
        int? tvdbId,
        int? tmdbId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sonarrId);

        if (tvdbId is not > 0 && tmdbId is not > 0)
            throw new InvalidOperationException(
                "A stable TVDb or TMDb identity is required; refresh ranking before deleting.");

        var series = (await client
                         .GetSeriesAsync(cancellationToken)
                         .ConfigureAwait(false)).SingleOrDefault(item => item.Id == sonarrId) ??
                     throw new InvalidOperationException("The series no longer exists in Sonarr.");

        if ((tvdbId is > 0 && series.TvdbId != tvdbId) || (tmdbId is > 0 && series.TmdbId != tmdbId))
            throw new InvalidOperationException("The Sonarr series identity changed; refresh ranking before deleting.");

        await client
            .DeleteSeriesAsync(sonarrId, cancellationToken)
            .ConfigureAwait(false);
    }
}
