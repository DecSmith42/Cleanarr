namespace Cleanarr.Sonarr;

/// <summary>What Sonarr answered to one episode-file DELETE.</summary>
public enum SonarrEpisodeFileDeleteResult
{
    /// <summary>Sonarr accepted the DELETE.</summary>
    Deleted,

    /// <summary>
    ///     Sonarr answered 404. The file may already be gone, or the request may have reached the wrong place (a proxy
    ///     can answer 404 to everything), so a caller must confirm with a fresh episode-file read before treating it as
    ///     absent.
    /// </summary>
    NotFound,
}

internal sealed class SonarrEpisodesMonitoredRequest
{
    public required IReadOnlyList<int> EpisodeIds { get; init; }

    public required bool Monitored { get; init; }
}

/// <summary>
///     The two fields Cleanarr reads from each episode in the monitor response. An episode with no <c>id</c> fails
///     the read.
/// </summary>
internal sealed class SonarrMonitoredEpisode
{
    [JsonRequired]
    public int Id { get; init; }

    public bool? Monitored { get; init; }
}
