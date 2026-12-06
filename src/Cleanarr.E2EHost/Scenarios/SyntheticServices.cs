namespace Cleanarr.E2EHost.Scenarios;

/// <summary>Builds deterministic, synthetic "healthy" integration status responses shared by every scenario.</summary>
internal static class SyntheticServices
{
    public static RadarrSystemStatus HealthyRadarrStatus(DateTimeOffset utcNow) =>
        new("Radarr", "Cleanarr-E2E-Radarr", "5.14.0.9383", "master", null, utcNow.AddDays(-1), false);

    public static SonarrSystemStatus HealthySonarrStatus(DateTimeOffset utcNow) =>
        new("Sonarr", "Cleanarr-E2E-Sonarr", "4.0.10.2544", "main", null, utcNow.AddDays(-1), false);

    public static PlexIdentity HealthyPlexIdentity() =>
        new(0, true, "e2e-synthetic-plex-server", "1.41.0.0000");

    public static TautulliInfo HealthyTautulliInfo() =>
        new("v2.15.2", "git", "master", "0000000000000000000000000000000000000", "Linux", "6.6.0", "3.12.0");

    public static SeerrServerStatus HealthySeerrStatus() =>
        new("2.7.3", true, true, true);
}
