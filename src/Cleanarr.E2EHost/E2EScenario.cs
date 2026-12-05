namespace Cleanarr.E2EHost;

/// <summary>
///     A named, strongly typed synthetic data scenario the E2E host can be started with. Each scenario is
///     deterministic (fixed UTC timestamps, stable synthetic identifiers) and never depends on a real
///     user's library, credentials, or activity.
/// </summary>
public enum E2EScenario
{
    /// <summary>
    ///     Healthy services, several Radarr movies, watch activity, ratings, a completed ranking run,
    ///     storage recommendations, score breakdowns, an active protection rule, and a healthy Seerr
    ///     with synthetic movie and TV requests, one of them a conflicting TV request. Both request rules stay
    ///     off, so the requests change no rankable, protected, or recommended row.
    /// </summary>
    Populated,

    /// <summary>
    ///     Healthy services with no movies, no ranking snapshots, and no protection rules. Seerr is not
    ///     configured.
    /// </summary>
    Empty,

    /// <summary>
    ///     Released/rankable, protected (grace period and manual), ineligible, ambiguously correlated,
    ///     stale, and missing-data ranking snapshots, each with a visible explanation.
    /// </summary>
    ProtectedIncomplete,

    /// <summary>
    ///     Independent Radarr/Tautulli/TMDb/Plex/Sonarr/Seerr and movie storage-measurement failures, rendered
    ///     without crashing unrelated sections of the UI.
    /// </summary>
    IntegrationErrors,

    /// <summary>
    ///     No pre-existing ranking run and artificially delayed (but ultimately successful) integration
    ///     clients (Seerr included), so loading indicators and disabled controls can be observed deterministically.
    /// </summary>
    Loading,

    /// <summary>
    ///     A clean, fresh movie ranking whose storage preview recommends several movies, and a saved movie automation
    ///     policy in dry-run mode approved against the current ranking policy, so a manual automation dry-run plans
    ///     items. After the ranking, one recommended movie's Radarr record is changed to look recently added, so the
    ///     dry-run's revalidation refuses it while the others would be deleted. No automation run is recorded at
    ///     startup, and TV automation stays off.
    /// </summary>
    Automation,

    /// <summary>
    ///     Volume mode: four configured volumes with Radarr and Sonarr path mappings onto them and a fake volume
    ///     measurement service. disk_a is available with a movie and TV deficit, disk_b failed to measure, and disk_c and
    ///     disk_d share one identity, so they form the group "disk_c + disk_d", also with a deficit for both libraries.
    ///     A real movie run and a real TV run complete in volume mode with the layout fingerprint, per-item allocations
    ///     and per-volume measurement rows. One movie is outside every mapping, one is on the withheld disk_b, and one
    ///     series reports no path, so each is listed as not counted on any volume. Seerr is not configured and season
    ///     candidates stay off.
    /// </summary>
    MultiVolume,
}
