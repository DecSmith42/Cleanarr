namespace Cleanarr.Radarr;

/// <summary>
///     The Radarr media-management setting that changes what a movie deletion does. The recycle-bin path is reduced to
///     <see cref="RecycleBinConfigured" /> inside <see cref="RadarrClient" />, so the path itself never leaves the
///     client. This type must never gain a string member.
/// </summary>
/// <param name="RecycleBinConfigured">
///     Whether Radarr has a recycle bin, so a deleted file is moved there rather than deleted permanently.
/// </param>
public readonly record struct RadarrMediaManagementSettings(bool RecycleBinConfigured);

internal sealed class RadarrMediaManagementConfigResponse
{
    // Required only to recognise the media-management resource, so an unrelated JSON object is refused. Not returned.
    [JsonRequired]
    public bool AutoUnmonitorPreviouslyDownloadedMovies { get; init; }

    // Radarr omits null properties when it writes JSON, so a missing recycle bin is the same as an unset one.
    public string? RecycleBin { get; init; }
}
