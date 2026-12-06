namespace Cleanarr.Seerr.Models;

/// <summary>
///     One Seerr user, reduced to what matching a requester to a Plex account needs. Seerr's user name, display name,
///     email and avatar are never read.
/// </summary>
/// <param name="Id">The Seerr user ID, always positive.</param>
/// <param name="Kind">How the user signs in to Seerr.</param>
/// <param name="PlexAccountId">
///     The plex.tv account ID linked to the user (Seerr's <c>plexId</c>), always positive, or null when the user has no
///     Plex link.
/// </param>
/// <remarks>
///     Both IDs are user activity data: never log them or put them in a message. <see cref="ToString" /> prints neither.
/// </remarks>
public sealed record SeerrUser(int Id, SeerrUserKind Kind, long? PlexAccountId)
{
    public override string ToString() => nameof(SeerrUser);
}
