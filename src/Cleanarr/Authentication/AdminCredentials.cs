using System.Security.Cryptography;
using System.Text;

namespace Cleanarr.Authentication;

/// <summary>
///     Checks a login against the configured admin. The password is always verified and both results are combined
///     without short-circuiting, so a wrong username costs the same as a wrong password.
/// </summary>
internal sealed class AdminCredentials(string username, string passwordHash)
{
    private readonly byte[] _usernameDigest = Digest(username);

    public bool Verify(string candidateUsername, string candidatePassword)
    {
        var usernameMatches = CryptographicOperations.FixedTimeEquals(Digest(candidateUsername), _usernameDigest);
        var passwordMatches = AdminPasswordHash.Verify(passwordHash, candidatePassword);

        return usernameMatches & passwordMatches;
    }

    private static byte[] Digest(string value) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
