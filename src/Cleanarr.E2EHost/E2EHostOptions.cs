namespace Cleanarr.E2EHost;

/// <summary>Optional settings for an E2E host. The defaults match a normal scenario run.</summary>
public sealed record E2EHostOptions
{
    /// <summary>Replaces the system clock behind sessions and cookies, so a test can move past their expiry.</summary>
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>Maps extra endpoints after the application's own, for a test that needs a route to misbehave.</summary>
    public Action<IEndpointRouteBuilder>? MapTestEndpoints { get; init; }

    /// <summary>
    ///     Sets <c>ReverseProxy:TrustedProxies</c>. The test client connects from <c>127.0.0.1</c>, so that value
    ///     simulates a proxy on the same machine. This is the only configuration value a test can set (the master switch below
    ///     is registered directly, not configured), so no test can weaken
    ///     <c>Auth</c> or <c>AllowedHosts</c>.
    /// </summary>
    public string? TrustedProxies { get; init; }

    /// <summary>
    ///     Receives every log entry at <see cref="LogLevel.Debug" /> and above, past the configured category filters, so a
    ///     privacy test can inspect what the host logs. It only observes; it changes no other provider or setting.
    /// </summary>
    public ILoggerProvider? LoggerProvider { get; init; }

    /// <summary>
    ///     The host's pinned automation master switch (<c>Automation:AllowExecution</c> in production). Off by default, as
    ///     in production; only tests of automated execution turn it on. It changes no authentication or host setting.
    /// </summary>
    public bool AllowAutomationExecution { get; init; }
}
