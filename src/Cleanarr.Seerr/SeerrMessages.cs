namespace Cleanarr.Seerr;

/// <summary>
///     Fixed failure messages a caller may need to recognise. They name no address, key, user or title.
/// </summary>
public static class SeerrMessages
{
    /// <summary>
    ///     The message of the <see cref="InvalidDataException" /> that <see cref="ISeerrClient.GetUsersAsync" /> throws
    ///     when the API key's user has neither <c>ADMIN</c> nor <c>MANAGE_USERS</c>.
    /// </summary>
    public const string CannotReadUserPlexAccounts =
        "The Seerr API key cannot read users' Plex accounts; it needs the Admin or Manage Users permission.";
}
