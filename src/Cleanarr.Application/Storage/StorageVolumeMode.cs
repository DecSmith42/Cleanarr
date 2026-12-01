namespace Cleanarr.Application.Storage;

/// <summary>
///     The fixed texts of volume mode (a non-legacy <see cref="StorageLayout" />). Each one withholds every volume group
///     of a library, or names a preview that volume mode does not offer.
/// </summary>
public static class StorageVolumeMode
{
    public const string NoRadarrMappingsReason = "No Radarr path mappings are configured.";

    public const string NoSonarrMappingsReason = "No Sonarr path mappings are configured.";

    /// <summary>The snapshots' run has no layout fingerprint: it ran in legacy mode or before fingerprints existed.</summary>
    public const string RankingPredatesLayoutReason =
        "The latest ranking predates the current storage volume configuration.";

    /// <summary>The snapshots' run ranked under another layout.</summary>
    public const string LayoutChangedReason = "The storage volume configuration changed after the latest ranking.";

    /// <summary>The snapshots do not all belong to one run, so no single run's allocations describe them.</summary>
    public const string MixedRunsReason = "The latest ranking's snapshots do not belong to one ranking run.";

    /// <summary>
    ///     The TV workflow was asked for a preview without the ranking run's fingerprint and storage allocations, which
    ///     volume mode needs.
    /// </summary>
    public const string TvRunContextMissingReason =
        "TV storage recommendations need the ranking run's storage allocations.";

    /// <summary>
    ///     Why the single TV preview is unavailable in volume mode: the per-volume previews are in
    ///     <see cref="Cleanarr.Application.Television.TvStorageRecommendation.Volumes" />.
    /// </summary>
    public const string TvShownPerVolumeReason = "TV storage recommendations are shown per volume.";

    /// <summary>
    ///     The fixed reason for withholding design 06's season preview in volume mode. No season preview exists yet; the
    ///     PR that adds it withholds it with this text.
    /// </summary>
    public const string SeasonPreviewUnavailableReason =
        "Season previews are not available when storage volumes are configured.";
}
