namespace Cleanarr.Tautulli;

[method: JsonConstructor]
public sealed class TautulliInfo(
    string? tautulliVersion,
    string? tautulliInstallType,
    string? tautulliBranch,
    string? tautulliCommit,
    string? tautulliPlatform,
    string? tautulliPlatformRelease,
    string? tautulliPythonVersion
)
{
    [JsonPropertyName("tautulli_version")]
    public string? TautulliVersion { get; } = tautulliVersion;

    [JsonPropertyName("tautulli_install_type")]
    public string? TautulliInstallType { get; } = tautulliInstallType;

    [JsonPropertyName("tautulli_branch")]
    public string? TautulliBranch { get; } = tautulliBranch;

    [JsonPropertyName("tautulli_commit")]
    public string? TautulliCommit { get; } = tautulliCommit;

    [JsonPropertyName("tautulli_platform")]
    public string? TautulliPlatform { get; } = tautulliPlatform;

    [JsonPropertyName("tautulli_platform_release")]
    public string? TautulliPlatformRelease { get; } = tautulliPlatformRelease;

    [JsonPropertyName("tautulli_python_version")]
    public string? TautulliPythonVersion { get; } = tautulliPythonVersion;
}
