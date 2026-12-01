namespace Cleanarr.Sonarr;

/// <summary>
///     The two Sonarr media-management settings that change what a file deletion does. The recycle-bin path is reduced
///     to <see cref="RecycleBinConfigured" /> inside <see cref="SonarrClient" />, so the path itself never leaves the
///     client. This type must never gain a string member.
/// </summary>
/// <param name="AutoUnmonitorPreviouslyDownloadedEpisodes">
///     Whether Sonarr unmonitors an episode when its file is deleted.
/// </param>
/// <param name="RecycleBinConfigured">
///     Whether Sonarr has a recycle bin, so a deleted file is moved there rather than deleted permanently.
/// </param>
public readonly record struct SonarrMediaManagementSettings(
    bool AutoUnmonitorPreviouslyDownloadedEpisodes,
    bool RecycleBinConfigured
);

internal sealed class SonarrMediaManagementConfigResponse
{
    [JsonRequired]
    public bool AutoUnmonitorPreviouslyDownloadedEpisodes { get; init; }

    // Sonarr omits null properties when it writes JSON, so a missing recycle bin is the same as an unset one.
    public string? RecycleBin { get; init; }
}
