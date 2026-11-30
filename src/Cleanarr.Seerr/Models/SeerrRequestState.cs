namespace Cleanarr.Seerr.Models;

/// <summary>
///     Seerr's <c>MediaRequestStatus</c>. Any value Seerr adds later maps to <see cref="Unknown" />.
/// </summary>
public enum SeerrRequestState
{
    Unknown = 0,
    Pending = 1,
    Approved = 2,
    Declined = 3,
    Failed = 4,
    Completed = 5,
}
