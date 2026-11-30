namespace Cleanarr.Application.Storage;

/// <summary>
///     The interim state of volume mode. Volumes and mappings are validated at startup, but per-volume measurement and
///     recommendations are not implemented, so both libraries withhold every storage recommendation.
/// </summary>
public static class StorageVolumeMode
{
    public const string RecommendationsUnavailableReason =
        "Per-volume storage recommendations are not available in this version.";
}
