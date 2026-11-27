namespace Cleanarr.Authentication;

/// <summary>
///     Fail-closed validation of the authentication configuration. Runs during composition, before the host is
///     built, so a misconfigured process never migrates a database, starts the scheduler, or opens a listener. There
///     is no bypass in any environment. Messages name keys only and never include configured values.
/// </summary>
public static class CleanarrAuthConfiguration
{
    public const string UsernameKey = "Auth:Username";
    public const string PasswordHashKey = "Auth:PasswordHash";
    public const string RequireSecureCookieKey = "Auth:RequireSecureCookie";
    public const string AllowedHostsKey = "AllowedHosts";

    /// <summary>The longest username login accepts, so startup refuses anything longer.</summary>
    public const int MaximumUsernameLength = 256;

    private const string HashHelp = "Run the application with the 'hash-password' argument to generate one.";

    /// <summary>Throws <see cref="InvalidOperationException" /> unless the configuration is safe to start with.</summary>
    public static void Validate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var username = configuration[UsernameKey];

        if (string.IsNullOrWhiteSpace(username))
            throw new InvalidOperationException($"Cleanarr will not start: {UsernameKey} is not set.");

        if (username.Length > MaximumUsernameLength)
            throw new InvalidOperationException(
                $"Cleanarr will not start: {UsernameKey} is longer than {MaximumUsernameLength} characters.");

        var passwordHash = configuration[PasswordHashKey];

        if (string.IsNullOrWhiteSpace(passwordHash))
            throw new InvalidOperationException($"Cleanarr will not start: {PasswordHashKey} is not set. {HashHelp}");

        if (!AdminPasswordHash.IsValid(passwordHash))
            throw new InvalidOperationException(
                $"Cleanarr will not start: {PasswordHashKey} is not a valid password hash. {HashHelp}");

        ValidateAllowedHosts(configuration[AllowedHostsKey]);
    }

    /// <summary>
    ///     Whether <paramref name="host" /> is one of the entries the host filter treats as "allow everything". One
    ///     such entry disables filtering for the whole list. Subdomain wildcards such as <c>*.home.lan</c> are not.
    /// </summary>
    internal static bool IsTopLevelWildcard(string host) =>
        host is "*" or "[::]" or "0.0.0.0";

    private static void ValidateAllowedHosts(string? allowedHosts)
    {
        if (string.IsNullOrWhiteSpace(allowedHosts))
            throw new InvalidOperationException($"Cleanarr will not start: {AllowedHostsKey} is not set.");

        var entries = allowedHosts.Split(';');

        if (entries.Any(entry => entry.Length == 0 || entry != entry.Trim()))
            throw new InvalidOperationException(
                $"Cleanarr will not start: {AllowedHostsKey} has a blank entry or an entry with surrounding whitespace.");

        if (entries.Any(IsTopLevelWildcard))
            throw new InvalidOperationException(
                $"Cleanarr will not start: {AllowedHostsKey} has an entry that disables host filtering. " +
                "List the host names and addresses used to reach Cleanarr; '*', '[::]' and '0.0.0.0' are refused.");
    }
}
