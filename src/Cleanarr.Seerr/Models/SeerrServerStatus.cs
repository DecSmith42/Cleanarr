namespace Cleanarr.Seerr.Models;

/// <summary>
///     The Seerr server version and whether the configured API key can view every request.
/// </summary>
/// <param name="Version">The Seerr version reported by the public status endpoint.</param>
/// <param name="CanViewAllRequests">
///     Whether the key's user has <c>ADMIN</c>, <c>MANAGE_REQUESTS</c> or <c>REQUEST_VIEW</c>. Without one, Seerr returns
///     only that user's own requests and history would be incomplete.
/// </param>
public sealed record SeerrServerStatus(string Version, bool CanViewAllRequests);
