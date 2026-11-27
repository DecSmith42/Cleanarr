namespace Cleanarr.E2EHost;

/// <summary>Optional settings for an E2E host. The defaults match a normal scenario run.</summary>
public sealed record E2EHostOptions
{
    /// <summary>Replaces the system clock behind sessions and cookies, so a test can move past their expiry.</summary>
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>Maps extra endpoints after the application's own, for a test that needs a route to misbehave.</summary>
    public Action<IEndpointRouteBuilder>? MapTestEndpoints { get; init; }
}
