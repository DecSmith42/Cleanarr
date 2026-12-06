namespace Cleanarr.Seerr.Models;

/// <summary>
///     Seerr's <c>MediaStatus</c>, for the <c>status</c> and <c>status4k</c> fields of a media record. The numbers are
///     Seerr's own (<c>constants/media.ts</c>); a value this version does not know is never mapped to one of these.
/// </summary>
public enum SeerrMediaStatus
{
    Unknown = 1,
    Pending = 2,
    Processing = 3,
    PartiallyAvailable = 4,
    Available = 5,
    Blocklisted = 6,
    Deleted = 7,
}
