using System.Globalization;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Environment-configurable knobs for the browser harness. Every value has a deterministic default so
///     an unconfigured local or CI run behaves identically; overrides exist so an agent can point
///     artifacts at a scratch directory, run headed, or slow the browser down while inspecting the UI.
/// </summary>
public sealed class E2EOptions
{
    /// <summary>Overrides the root artifact directory (default: the repository's <c>artifacts</c> folder).</summary>
    public const string ArtifactsRootVariable = "CLEANARR_E2E_ARTIFACTS_ROOT";

    /// <summary>
    ///     Overrides the Playwright artifact directory. A relative value is resolved against
    ///     <see cref="ArtifactsRoot" /> (default: <c>playwright</c>).
    /// </summary>
    public const string PlaywrightDirectoryVariable = "CLEANARR_E2E_PLAYWRIGHT_DIRECTORY";

    /// <summary>Set to <c>1</c>/<c>true</c> to launch a visible browser instead of headless Chromium.</summary>
    public const string HeadedVariable = "CLEANARR_E2E_HEADED";

    /// <summary>Delays every Playwright operation by this many milliseconds (headed inspection aid).</summary>
    public const string SlowMoVariable = "CLEANARR_E2E_SLOWMO_MS";

    /// <summary>Navigation/readiness timeout in milliseconds.</summary>
    public const string NavigationTimeoutVariable = "CLEANARR_E2E_NAVIGATION_TIMEOUT_MS";

    /// <summary>Retrying-assertion timeout in milliseconds.</summary>
    public const string ExpectTimeoutVariable = "CLEANARR_E2E_EXPECT_TIMEOUT_MS";

    /// <summary>Individual action (click/fill) timeout in milliseconds.</summary>
    public const string ActionTimeoutVariable = "CLEANARR_E2E_ACTION_TIMEOUT_MS";

    /// <summary><c>all</c> (default), <c>failures</c>, or <c>off</c>: when a Playwright trace ZIP is kept.</summary>
    public const string TraceModeVariable = "CLEANARR_E2E_TRACE";

    /// <summary>The process-wide options, resolved once from the environment.</summary>
    public static E2EOptions Current { get; } = Create();

    /// <summary>The root artifact directory. Generated files are never committed.</summary>
    public required string ArtifactsRoot { get; init; }

    /// <summary>The directory browser artifacts (screenshots, HTML, traces, logs, manifest) are written to.</summary>
    public required string PlaywrightArtifactsDirectory { get; init; }

    /// <summary>Whether Chromium runs headless.</summary>
    public required bool Headless { get; init; }

    /// <summary>Artificial per-operation delay, in milliseconds, or <see langword="null" /> for none.</summary>
    public float? SlowMoMilliseconds { get; init; }

    /// <summary>Navigation and readiness timeout, in milliseconds.</summary>
    public required float NavigationTimeoutMilliseconds { get; init; }

    /// <summary>Retrying-assertion timeout, in milliseconds.</summary>
    public required float ExpectTimeoutMilliseconds { get; init; }

    /// <summary>Individual action timeout, in milliseconds.</summary>
    public required float ActionTimeoutMilliseconds { get; init; }

    /// <summary>When Playwright traces are retained.</summary>
    public required TraceMode TraceMode { get; init; }

    private static E2EOptions Create()
    {
        var artifactsRoot = ReadString(ArtifactsRootVariable) ??
                            Path.Combine(RepositoryLocator.FindRepositoryRoot(), "artifacts");

        var playwrightDirectory = ReadString(PlaywrightDirectoryVariable) ?? "playwright";

        return new()
        {
            ArtifactsRoot = Path.GetFullPath(artifactsRoot),
            PlaywrightArtifactsDirectory = Path.GetFullPath(Path.Combine(artifactsRoot, playwrightDirectory)),
            Headless = !ReadBool(HeadedVariable, false),
            SlowMoMilliseconds = ReadFloat(SlowMoVariable) is { } slowMo and > 0
                ? slowMo
                : null,
            NavigationTimeoutMilliseconds = ReadFloat(NavigationTimeoutVariable) ?? 90_000,
            ExpectTimeoutMilliseconds = ReadFloat(ExpectTimeoutVariable) ?? 45_000,
            ActionTimeoutMilliseconds = ReadFloat(ActionTimeoutVariable) ?? 30_000,
            TraceMode = ReadTraceMode(),
        };
    }

    private static TraceMode ReadTraceMode() =>
        ReadString(TraceModeVariable)
                ?.Trim()
                .ToLowerInvariant() switch
            {
                "off" or "none" or "never" => TraceMode.Off,
                "failures" or "failure" or "retain-on-failure" => TraceMode.Failures,
                _ => TraceMode.All,
            };

    private static string? ReadString(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);

        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static bool ReadBool(string variable, bool fallback) =>
        ReadString(variable) switch
        {
            null => fallback,
            "1" or "true" or "TRUE" or "True" or "yes" or "Yes" => true,
            "0" or "false" or "FALSE" or "False" or "no" or "No" => false,
            _ => fallback,
        };

    private static float? ReadFloat(string variable) =>
        ReadString(variable) is { } value &&
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
}

/// <summary>When a Playwright trace ZIP is retained for a browser session.</summary>
public enum TraceMode
{
    /// <summary>Never record a trace.</summary>
    Off,

    /// <summary>Record a trace but only keep it when the session failed.</summary>
    Failures,

    /// <summary>Always keep the trace (default: traces are the primary agent review aid).</summary>
    All,
}
