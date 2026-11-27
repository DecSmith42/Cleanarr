using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Cleanarr.Authentication;

/// <summary>
///     The process's one session generation. A session is current only while its generation matches and its expiry
///     has not passed, so <see cref="RevokeAll" /> ends every session and a restart signs everyone out.
/// </summary>
public sealed class AdminSessions(TimeProvider timeProvider)
{
    /// <summary>How long a session lasts. It does not slide.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    private const string GenerationClaim = "cleanarr:gen";
    private const string ExpiryClaim = "cleanarr:exp";

    // Stable across logins, so an antiforgery token issued under an earlier session still validates.
    private const string AdminIdentifier = "admin";

    private volatile string _generation = NewGeneration();

    /// <summary>Creates the principal for a new session that expires <see cref="Lifetime" /> from now.</summary>
    public ClaimsPrincipal CreatePrincipal(string username)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);

        var expires = timeProvider
            .GetUtcNow()
            .Add(Lifetime);

        return new(new ClaimsIdentity([
                new(ClaimTypes.NameIdentifier, AdminIdentifier),
                new(ClaimTypes.Name, username),
                new(GenerationClaim, _generation),
                new(ExpiryClaim, expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme));
    }

    /// <summary>The expiry recorded on <paramref name="principal" />, or null when it is missing or malformed.</summary>
    public static DateTimeOffset? ExpiresUtc(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);

        var value = principal.FindFirst(ExpiryClaim)?.Value;

        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return null;

        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Whether <paramref name="principal" /> carries the current generation and has not expired.</summary>
    public bool IsCurrent(ClaimsPrincipal? principal)
    {
        if (principal is null)
            return false;

        return principal.FindFirst(GenerationClaim)?.Value == _generation &&
               ExpiresUtc(principal) is { } expires &&
               expires > timeProvider.GetUtcNow();
    }

    /// <summary>Ends every session, on every device.</summary>
    public void RevokeAll() =>
        _generation = NewGeneration();

    private static string NewGeneration() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
}
