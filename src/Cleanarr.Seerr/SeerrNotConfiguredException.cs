namespace Cleanarr.Seerr;

/// <summary>
///     Thrown by <see cref="UnconfiguredSeerrClient" /> for every call. Seerr is optional, and a caller that needs its
///     data must treat this as data that is unavailable, never as permission.
/// </summary>
public sealed class SeerrNotConfiguredException() : InvalidOperationException("Seerr is not configured.");
