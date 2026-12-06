namespace Cleanarr.Seerr.Models;

/// <summary>
///     The complete Seerr user list, read with a permission that includes every user's Plex account link.
/// </summary>
/// <param name="Users">Every Seerr user, in ascending ID order. IDs are unique.</param>
/// <param name="RetrievedUtc">When the read started.</param>
/// <remarks><see cref="ToString" /> prints only the number of users.</remarks>
public sealed record SeerrUserList(IReadOnlyList<SeerrUser> Users, DateTimeOffset RetrievedUtc)
{
    public override string ToString() =>
        string.Concat(nameof(SeerrUserList),
            " { Count = ",
            Users.Count.ToString(CultureInfo.InvariantCulture),
            " }");
}
