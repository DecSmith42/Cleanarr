namespace Cleanarr.Sonarr;

/// <summary>
///     One item of Sonarr's download queue for a series. Released Sonarr v4 reports one item per episode, with its
///     episode and season. Sonarr's development branch reports one item per download and leaves both values null. A
///     caller must therefore treat a queued <see cref="SeasonNumber" /> as queued too, and an item with neither value as
///     covering the whole series.
/// </summary>
/// <param name="Id">Sonarr's queue item ID.</param>
/// <param name="SeriesId">The Sonarr series ID, always the requested series.</param>
/// <param name="EpisodeId">The Sonarr episode ID, or null when Sonarr did not attribute the item to an episode.</param>
/// <param name="SeasonNumber">The season number, or null when Sonarr did not report one.</param>
public sealed record SonarrQueueItem(int Id, int SeriesId, int? EpisodeId, int? SeasonNumber);

internal sealed class SonarrQueuePage
{
    [JsonRequired]
    public int Page { get; init; }

    [JsonRequired]
    public int TotalRecords { get; init; }

    [JsonRequired]
    public IReadOnlyList<SonarrQueueRecord?> Records { get; init; } = [];
}

internal sealed class SonarrQueueRecord
{
    [JsonRequired]
    public int Id { get; init; }

    public int? SeriesId { get; init; }

    public int? EpisodeId { get; init; }

    public int? SeasonNumber { get; init; }
}
