using Cleanarr.Domain.Television;
using Cleanarr.Sonarr;

namespace Cleanarr.Application.Television;

/// <summary>
///     One series' scoring input and, beside it, where Sonarr reports its files. The location never enters the scoring
///     input, so the evaluator never sees a path.
/// </summary>
public sealed record SonarrSeriesInput(SeriesScoringInput Input, ArrStorageLocation StorageLocation);

public interface ISonarrInventoryProvider
{
    Task<IReadOnlyList<SonarrSeries>> GetSeriesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Builds the series' scoring input and its storage location: the series folder and the path of every
    ///     ID-deduplicated episode file. When the episode files cannot be read, the location holds the folder only.
    /// </summary>
    Task<SonarrSeriesInput> GetInputAsync(
        SonarrSeries series,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}

public sealed class SonarrInventoryProvider(ISonarrClient client) : ISonarrInventoryProvider
{
    public async Task<IReadOnlyList<SonarrSeries>> GetSeriesAsync(CancellationToken cancellationToken = default)
    {
        var series = await client
            .GetSeriesAsync(cancellationToken)
            .ConfigureAwait(false);

        if (series.Any(s => s.Id <= 0) ||
            series
                .Select(s => s.Id)
                .Distinct()
                .Count() !=
            series.Count)
            throw new InvalidOperationException("Sonarr inventory has invalid or duplicate series identities.");

        return series;
    }

    public async Task<SonarrSeriesInput> GetInputAsync(
        SonarrSeries series,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var input = new SeriesScoringInput
        {
            Identity = new(series.Id,
                series.TvdbId is > 0
                    ? series.TvdbId
                    : null,
                series.TmdbId is > 0
                    ? series.TmdbId
                    : null,
                string.IsNullOrWhiteSpace(series.ImdbId)
                    ? null
                    : series.ImdbId.Trim()),
            Title = series.Title,
            Year = series.Year ?? 0,
            SeriesType = series.SeriesType,
            SeriesAddedUtc = series.Added,
            Tags = series.Tags,
            InventoryAsOfUtc = now,
            Lifecycle = series.Status.ToLowerInvariant() switch
            {
                "continuing" => SeriesLifecycle.Continuing, "ended" => SeriesLifecycle.Ended,
                "upcoming" => SeriesLifecycle.Upcoming, "deleted" => SeriesLifecycle.Deleted,
                _ => SeriesLifecycle.Unknown,
            },
        };

        try
        {
            var episodes = await client
                .GetEpisodesAsync(series.Id, cancellationToken)
                .ConfigureAwait(false);

            var files = await client
                .GetEpisodeFilesAsync(series.Id, cancellationToken)
                .ConfigureAwait(false);

            var uniqueFiles = files
                .DistinctBy(f => f.Id)
                .ToArray();

            if (episodes.Any(e => e.Id <= 0 || e.SeriesId != series.Id || e.SeasonNumber < 0 || e.EpisodeNumber < 0) ||
                episodes
                    .Select(e => e.Id)
                    .Distinct()
                    .Count() !=
                episodes.Count ||
                files.Any(f => f.Id <= 0 || f.SeriesId != series.Id || f.Size < 0) ||
                files
                    .GroupBy(f => f.Id)
                    .Any(g => g
                                  .Distinct()
                                  .Count() >
                              1) ||
                episodes.Any(e => e.HasFile == true && e.EpisodeFileId is not > 0) ||
                episodes.Any(e => e.EpisodeFileId is > 0 && uniqueFiles.All(f => f.Id != e.EpisodeFileId)) ||
                uniqueFiles.Any(f => episodes.All(e => e.EpisodeFileId != f.Id)))
                throw new InvalidOperationException("Episode and file identities are inconsistent.");

            var storedBytes = uniqueFiles.Sum(f => f.Size);

            if (series.Statistics?.SizeOnDisk > storedBytes ||
                series.Statistics?.TotalEpisodeCount > episodes.Count ||
                series.Statistics?.EpisodeFileCount >
                Math.Max(uniqueFiles.Length, episodes.Count(e => e.EpisodeFileId is > 0)))
                throw new InvalidOperationException(
                    "Sonarr summary indicates the returned episode/file inventory is incomplete.");

            return new(input with
            {
                InventoryComplete = true,
                Files = uniqueFiles
                    .Select(f => new SeriesFile(f.Id, f.Size, f.DateAdded, f.SeasonNumber))
                    .ToArray(),
                Episodes = episodes
                    .Select(e => new SeriesEpisode(e.Id,
                        e.SeasonNumber,
                        e.EpisodeNumber,
                        e.AirDateUtc,
                        e.EpisodeFileId is > 0
                            ? e.EpisodeFileId
                            : null))
                    .ToArray(),
            },
                new ArrStorageLocation(series.Path,
                [
                    .. uniqueFiles.Select(f => f.Path),
                ]));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            return new(input with
                {
                    SourceFindings =
                    [
                        new("sonarr-series-incomplete",
                            "Sonarr episode/file inventory is unavailable or inconsistent for this series."),
                    ],
                },
                new ArrStorageLocation(series.Path, []));
        }
    }
}
