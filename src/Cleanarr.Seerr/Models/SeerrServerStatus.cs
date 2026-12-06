namespace Cleanarr.Seerr.Models;

/// <summary>
///     The Seerr server version and what the configured API key can read.
/// </summary>
/// <param name="Version">The Seerr version reported by the public status endpoint.</param>
/// <param name="CanViewAllRequests">
///     Whether the key's user has <c>ADMIN</c>, <c>MANAGE_REQUESTS</c> or <c>REQUEST_VIEW</c>. Without one, Seerr returns
///     only that user's own requests and history would be incomplete.
/// </param>
/// <param name="CanReadUserPlexAccounts">
///     Whether the key's user has <c>ADMIN</c> or <c>MANAGE_USERS</c>, which the requester watch signal needs. Without
///     either, Seerr leaves every user's Plex account link out and <see cref="ISeerrClient.GetUsersAsync" /> fails.
/// </param>
/// <param name="CanManageRequests">
///     Whether the key's user has <c>ADMIN</c> or <c>MANAGE_REQUESTS</c>, which clearing a media record after a deletion
///     needs (design 09). Without either, Seerr refuses <see cref="ISeerrClient.DeleteMediaRecordAsync" /> with 403.
/// </param>
public sealed record SeerrServerStatus(
    string Version,
    bool CanViewAllRequests,
    bool CanReadUserPlexAccounts = false,
    bool CanManageRequests = false);
