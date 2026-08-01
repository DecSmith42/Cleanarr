namespace Cleanarr.Radarr;

[method: JsonConstructor]
public sealed class RadarrSystemStatus(
    string appName,
    string? instanceName,
    string version,
    string? branch,
    string? urlBase,
    DateTimeOffset startTime,
    bool isDocker
)
{
    [JsonRequired]
    [JsonPropertyName("appName")]
    public string AppName { get; init; } = appName;

    [JsonPropertyName("instanceName")]
    public string? InstanceName { get; } = instanceName;

    [JsonRequired]
    [JsonPropertyName("version")]
    public string Version { get; init; } = version;

    [JsonPropertyName("branch")]
    public string? Branch { get; } = branch;

    [JsonPropertyName("urlBase")]
    public string? UrlBase { get; } = urlBase;

    [JsonRequired]
    [JsonPropertyName("startTime")]
    public DateTimeOffset StartTime { get; init; } = startTime;

    [JsonRequired]
    [JsonPropertyName("isDocker")]
    public bool IsDocker { get; init; } = isDocker;
}
