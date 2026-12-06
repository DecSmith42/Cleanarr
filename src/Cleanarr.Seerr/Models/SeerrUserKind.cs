namespace Cleanarr.Seerr.Models;

/// <summary>
///     Seerr's <c>UserType</c>: how a Seerr user signs in. Any number Seerr adds later maps to <see cref="Unknown" />
///     rather than failing the user list, because the kind never decides a match: a user of any kind with a Plex
///     account link can be matched.
/// </summary>
public enum SeerrUserKind
{
    Unknown = 0,
    Plex = 1,
    Local = 2,
    Jellyfin = 3,
    Emby = 4,
}
