using System.Buffers.Binary;
using Microsoft.AspNetCore.Cryptography.KeyDerivation;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Cleanarr.Authentication;

/// <summary>
///     The stored admin password format: ASP.NET Core <see cref="PasswordHasher{TUser}" /> V3 output
///     (PBKDF2-HMAC-SHA512), base64 encoded.
/// </summary>
public static class AdminPasswordHash
{
    /// <summary>The iteration count used for newly generated hashes.</summary>
    public const int GenerationIterations = 210_000;

    /// <summary>The lowest iteration count a configured hash may use.</summary>
    public const int MinimumIterations = 100_000;

    /// <summary>The shortest password the <c>hash-password</c> command accepts.</summary>
    public const int MinimumPasswordLength = 15;

    /// <summary>The longest password login accepts, so the <c>hash-password</c> command refuses anything longer.</summary>
    public const int MaximumPasswordLength = 1024;

    private const byte FormatMarker = 0x01;
    private const int HeaderLength = 13;
    private const int MinimumSaltLength = 16;
    private const int MinimumSubkeyLength = 32;

    private static readonly object Subject = new();

    private static readonly PasswordHasher<object> Hasher = new(Options.Create(new PasswordHasherOptions
    {
        CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
        IterationCount = GenerationIterations,
    }));

    /// <summary>Hashes <paramref name="password" /> at <see cref="GenerationIterations" />.</summary>
    public static string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        return Hasher.HashPassword(Subject, password);
    }

    /// <summary>Whether <paramref name="hash" /> is structurally a hash this application accepts.</summary>
    public static bool IsValid(string? hash)
    {
        if (string.IsNullOrWhiteSpace(hash))
            return false;

        byte[] bytes;

        try
        {
            bytes = Convert.FromBase64String(hash);
        }
        catch (FormatException)
        {
            return false;
        }

        if (bytes.Length < HeaderLength || bytes[0] != FormatMarker)
            return false;

        var prf = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(1));
        var iterations = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(5));
        var saltLength = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(9));
        var subkeyLength = bytes.Length - HeaderLength - (long)saltLength;

        return prf == (uint)KeyDerivationPrf.HMACSHA512 &&
               iterations is >= MinimumIterations and <= int.MaxValue &&
               saltLength >= MinimumSaltLength &&
               subkeyLength >= MinimumSubkeyLength;
    }

    /// <summary>A hash below the current generation cost still verifies: the stored hash is the operator's to replace.</summary>
    internal static bool Verify(string hash, string password) =>
        Hasher.VerifyHashedPassword(Subject, hash, password) is
            PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded;
}
