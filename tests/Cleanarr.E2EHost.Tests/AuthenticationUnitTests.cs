using System.Buffers.Binary;
using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Cleanarr.Authentication;
using Cleanarr.E2EHost.Fakes;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Cleanarr.E2EHost.Tests;

/// <summary>Startup validation, password hashing, session state, and login throttling, with no host involved.</summary>
public sealed class AuthenticationUnitTests
{
    private const string SyntheticPassword = "synthetic-password-1234";
    private const string SafeHosts = "localhost;127.0.0.1;[::1]";

    private static readonly string ValidHash = AdminPasswordHash.Hash(SyntheticPassword);

    public static TheoryData<string> MalformedHashes =>
        new()
        {
            "plaintext-password",
            "not base64 !!!",
            "AQ==",
            Convert.ToBase64String(new byte[12]),
            ForgeHash(marker: 0x00),
            ForgeHash(prf: 1),
            ForgeHash(iterations: 99_999),
            ForgeHash(iterations: uint.MaxValue),
            ForgeHash(saltLength: 15),
            ForgeHash(subkeyLength: 31),
            ForgeHash(declaredSaltLength: 4_096),
            ForgeHash(declaredSaltLength: uint.MaxValue),
        };

    [Theory]
    [InlineData(null, ValidHashMarker)]
    [InlineData("", ValidHashMarker)]
    [InlineData("   ", ValidHashMarker)]
    [InlineData("admin", null)]
    [InlineData("admin", "")]
    [InlineData("admin", "   ")]
    public void Validate_MissingCredentials_Throws(string? username, string? passwordHash)
    {
        var configuration = Configuration(username,
            passwordHash == ValidHashMarker ? ValidHash : passwordHash,
            SafeHosts);

        Assert.Throws<InvalidOperationException>(() => CleanarrAuthConfiguration.Validate(configuration));
    }

    [Fact]
    public void Validate_UsernameLoginWouldRefuse_Throws()
    {
        var username = new string('u', CleanarrAuthConfiguration.MaximumUsernameLength + 1);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CleanarrAuthConfiguration.Validate(Configuration(username, ValidHash, SafeHosts)));

        Assert.Contains(CleanarrAuthConfiguration.UsernameKey, exception.Message);
        Assert.DoesNotContain(username, exception.Message);
    }

    [Fact]
    public void Validate_MaximumLengthUsername_Passes() =>
        CleanarrAuthConfiguration.Validate(Configuration(new('u', CleanarrAuthConfiguration.MaximumUsernameLength),
            ValidHash,
            SafeHosts));

    [Theory]
    [MemberData(nameof(MalformedHashes))]
    public void Validate_MalformedHash_Throws(string passwordHash)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            CleanarrAuthConfiguration.Validate(Configuration("admin", passwordHash, SafeHosts)));

        Assert.Contains(CleanarrAuthConfiguration.PasswordHashKey, exception.Message);
        Assert.Contains("hash-password", exception.Message);
    }

    [Fact]
    public void Validate_HashAtEveryMinimum_Passes() =>
        // The control for the theory above: each forged failure differs from this hash in one field only.
        CleanarrAuthConfiguration.Validate(Configuration("admin", ForgeHash(), SafeHosts));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(";")]
    [InlineData("*")]
    [InlineData("[::]")]
    [InlineData("0.0.0.0")]
    [InlineData("localhost;*")]
    [InlineData("localhost;0.0.0.0")]
    [InlineData("localhost;[::]")]
    [InlineData("localhost;")]
    [InlineData("localhost; 127.0.0.1")]
    [InlineData(" localhost")]
    public void Validate_UnsafeAllowedHosts_Throws(string? allowedHosts)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            CleanarrAuthConfiguration.Validate(Configuration("admin", ValidHash, allowedHosts)));

        Assert.Contains(CleanarrAuthConfiguration.AllowedHostsKey, exception.Message);
    }

    [Theory]
    [InlineData("synthetic-user-sentinel", "synthetic-hash-sentinel", SafeHosts)]
    [InlineData("synthetic-user-sentinel", null, SafeHosts)]
    [InlineData("synthetic-user-sentinel", ValidHashMarker, "synthetic-host-sentinel;*")]
    [InlineData("synthetic-user-sentinel", ValidHashMarker, "synthetic-host-sentinel;")]
    public void Validate_ExceptionMessage_ContainsNoValues(string username, string? passwordHash, string allowedHosts)
    {
        var hash = passwordHash == ValidHashMarker ? ValidHash : passwordHash;

        var exception = Assert.Throws<InvalidOperationException>(() =>
            CleanarrAuthConfiguration.Validate(Configuration(username, hash, allowedHosts)));

        Assert.DoesNotContain("sentinel", exception.Message);
        Assert.DoesNotContain(ValidHash, exception.Message);
    }

    [Theory]
    [InlineData(SafeHosts)]
    [InlineData("*.home.lan")]
    [InlineData("cleanarr.lan;192.168.1.50")]
    public void Validate_SafeHosts_Pass(string allowedHosts) =>
        CleanarrAuthConfiguration.Validate(Configuration("admin", ValidHash, allowedHosts));

    [Theory]
    [InlineData("*")]
    [InlineData("[::]")]
    [InlineData("0.0.0.0")]
    [InlineData("localhost", "*")]
    public void EnsureHostFiltering_WildcardOptions_Throws(params string[] allowedHosts)
    {
        using var host = HostWithFilter(allowedHosts);

        Assert.Throws<InvalidOperationException>(() => host.EnsureCleanarrHostFiltering());
    }

    [Fact]
    public void EnsureHostFiltering_EmptyOptions_Throws()
    {
        using var host = HostWithFilter();

        Assert.Throws<InvalidOperationException>(() => host.EnsureCleanarrHostFiltering());
    }

    [Fact]
    public void EnsureHostFiltering_RestrictedOptions_Pass()
    {
        using var host = HostWithFilter("localhost", "*.home.lan");

        host.EnsureCleanarrHostFiltering();
    }

    [Fact]
    public void HashCommand_ValidPassword_ProducesVerifiableHash()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = AdminPasswordHashCommand.Run(new StringReader(SyntheticPassword), output, error);

        var hash = output
            .ToString()
            .Trim();

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain(SyntheticPassword, error.ToString());
        Assert.DoesNotContain(hash, error.ToString());
        Assert.True(AdminPasswordHash.IsValid(hash));

        // Verified with the framework's hasher, so the test does not depend on the code that wrote the hash.
        var hasher = new PasswordHasher<object>();

        Assert.Equal(PasswordVerificationResult.Success,
            hasher.VerifyHashedPassword(new(), hash, SyntheticPassword));

        Assert.Equal(PasswordVerificationResult.Failed,
            hasher.VerifyHashedPassword(new(), hash, SyntheticPassword + "x"));

        Assert.True(new AdminCredentials("admin", hash).Verify("admin", SyntheticPassword));
    }

    [Theory]
    [InlineData("")]
    [InlineData("fourteen-chars")]
    public void HashCommand_ShortPassword_ExitsNonZeroWithoutHash(string password)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = AdminPasswordHashCommand.Run(new StringReader(password), output, error);

        Assert.Equal(1, exitCode);
        Assert.Empty(output.ToString());
        Assert.Contains("15", error.ToString());
    }

    [Fact]
    public void HashCommand_MinimumLengthPassword_Succeeds()
    {
        using var output = new StringWriter();

        Assert.Equal(0, AdminPasswordHashCommand.Run(new StringReader("fifteen-chars-x"), output, TextWriter.Null));
    }

    [Fact]
    public void HashCommand_MaximumLengthPassword_CanSignIn()
    {
        var password = new string('p', AdminPasswordHash.MaximumPasswordLength);
        using var output = new StringWriter();

        Assert.Equal(0, AdminPasswordHashCommand.Run(new StringReader(password), output, TextWriter.Null));

        var hash = output
            .ToString()
            .Trim();

        Assert.True(new AdminCredentials("admin", hash).Verify("admin", password));
    }

    [Fact]
    public void HashCommand_PasswordLoginWouldRefuse_ExitsNonZeroWithoutHash()
    {
        var password = new string('p', AdminPasswordHash.MaximumPasswordLength + 1);
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = AdminPasswordHashCommand.Run(new StringReader(password), output, error);

        Assert.Equal(1, exitCode);
        Assert.Empty(output.ToString());
        Assert.Contains("1024", error.ToString());
    }

    [Fact]
    public void HashCommand_RedirectedInput_SaysSoOnStderr()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        AdminPasswordHashCommand.Run(new StringReader(SyntheticPassword), output, error);

        Assert.Contains("not hidden or confirmed", error.ToString());
        Assert.DoesNotContain("redirected", output.ToString());
    }

    [Theory]
    [InlineData(true, "hash-password")]
    [InlineData(true, "hash-password", "synthetic-password-1234")]
    [InlineData(true, "hash-password", "--stray-flag")]
    [InlineData(false)]
    [InlineData(false, "--urls", "http://localhost:5000")]
    [InlineData(false, "Hash-Password")]
    public void HashCommand_IsRequested_OnlyByItsFirstArgument(bool expected, params string[] args) =>
        Assert.Equal(expected, AdminPasswordHashCommand.IsRequested(args));

    [Theory]
    [InlineData("hash-password", SyntheticPassword)]
    [InlineData("hash-password", "--stray-flag")]
    public void HashCommand_ExtraArguments_ExitNonZeroWithoutEchoOrHash(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = AdminPasswordHashCommand.Run(args, new StringReader(SyntheticPassword), output, error);

        Assert.Equal(1, exitCode);
        Assert.Empty(output.ToString());
        Assert.Contains("Usage", error.ToString());
        Assert.DoesNotContain(args[1], error.ToString());
    }

    [Fact]
    public void HashCommand_NoExtraArguments_ProducesHash()
    {
        using var output = new StringWriter();

        var exitCode = AdminPasswordHashCommand.Run(["hash-password"],
            new StringReader(SyntheticPassword),
            output,
            TextWriter.Null);

        Assert.Equal(0, exitCode);
        Assert.NotEmpty(output.ToString());
    }

    [Theory]
    [InlineData("admin", SyntheticPassword, true)]
    [InlineData("admin", "wrong-password-12345", false)]
    [InlineData("Admin", SyntheticPassword, false)]
    [InlineData("other", SyntheticPassword, false)]
    public void AdminCredentials_RequireBothExactValues(string username, string password, bool expected) =>
        Assert.Equal(expected, new AdminCredentials("admin", ValidHash).Verify(username, password));

    [Fact]
    public void AdminSessions_RevokeAll_InvalidatesPrincipals()
    {
        var sessions = new AdminSessions(TimeProvider.System);
        var before = sessions.CreatePrincipal("admin");

        Assert.True(sessions.IsCurrent(before));

        sessions.RevokeAll();

        Assert.False(sessions.IsCurrent(before));
        Assert.True(sessions.IsCurrent(sessions.CreatePrincipal("admin")));
    }

    [Fact]
    public void AdminSessions_PrincipalFromAnotherProcess_IsNotCurrent() =>
        Assert.False(new AdminSessions(TimeProvider.System).IsCurrent(new AdminSessions(TimeProvider.System)
            .CreatePrincipal("admin")));

    [Fact]
    public void AdminSessions_ExpiredOrMalformedClaims_AreNotCurrent()
    {
        var time = new ManualTimeProvider();
        var sessions = new AdminSessions(time);
        var principal = sessions.CreatePrincipal("admin");

        Assert.False(sessions.IsCurrent(null));
        Assert.False(sessions.IsCurrent(new()));
        Assert.False(sessions.IsCurrent(Without(principal, "cleanarr:gen")));
        Assert.False(sessions.IsCurrent(Without(principal, "cleanarr:exp")));

        foreach (var expiry in new[] { "", "soon", "-1", "1.5", "99999999999999999999", long.MaxValue.ToString(CultureInfo.InvariantCulture) })
            Assert.False(sessions.IsCurrent(WithExpiry(principal, expiry)));

        // A control: the rewritten principal is rejected for its expiry and nothing else.
        var stillValid = time
            .GetUtcNow()
            .AddHours(1)
            .ToUnixTimeSeconds()
            .ToString(CultureInfo.InvariantCulture);

        Assert.True(sessions.IsCurrent(WithExpiry(principal, stillValid)));

        time.Advance(AdminSessions.Lifetime - TimeSpan.FromMinutes(1));
        Assert.True(sessions.IsCurrent(principal));

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(sessions.IsCurrent(principal));
    }

    [Fact]
    public void LoginRateLimiter_PerIpRejections_DoNotConsumeGlobalQuota()
    {
        using var limiter = LoginRateLimiter.Create();

        var noisy = LoginContext("192.0.2.1");

        var admittedFromNoisyHost = Enumerable
            .Range(0, 100)
            .Count(_ => limiter
                .AttemptAcquire(noisy)
                .IsAcquired);

        Assert.Equal(LoginRateLimiter.PerAddressPermits, admittedFromNoisyHost);

        // Everything left of the global quota after the noisy host's admitted attempts stays available.
        for (var address = 0; address < LoginRateLimiter.GlobalPermits - LoginRateLimiter.PerAddressPermits; address++)
            Assert.True(limiter
                .AttemptAcquire(LoginContext($"198.51.100.{address + 1}"))
                .IsAcquired);
    }

    [Fact]
    public void LoginRateLimiter_GlobalLimit_BlocksManyAddresses()
    {
        using var limiter = LoginRateLimiter.Create();

        for (var address = 0; address < LoginRateLimiter.GlobalPermits; address++)
            Assert.True(limiter
                .AttemptAcquire(LoginContext($"198.51.100.{address + 1}"))
                .IsAcquired);

        Assert.False(limiter
            .AttemptAcquire(LoginContext("203.0.113.1"))
            .IsAcquired);
    }

    [Theory]
    [InlineData("::ffff:192.0.2.1", "192.0.2.1")]
    [InlineData("2001:db8:0:1::1", "2001:db8:0:1:ffff::2")]
    public void LoginRateLimiter_EquivalentAddresses_ShareOneLimit(string first, string second)
    {
        using var limiter = LoginRateLimiter.Create();

        for (var attempt = 0; attempt < LoginRateLimiter.PerAddressPermits; attempt++)
            Assert.True(limiter
                .AttemptAcquire(LoginContext(first))
                .IsAcquired);

        Assert.False(limiter
            .AttemptAcquire(LoginContext(second))
            .IsAcquired);
    }

    [Fact]
    public void LoginRateLimiter_ForwardedForHeader_DoesNotChangeTheAddress()
    {
        using var limiter = LoginRateLimiter.Create();

        for (var attempt = 0; attempt < LoginRateLimiter.PerAddressPermits; attempt++)
        {
            var context = LoginContext("192.0.2.1");
            context.Request.Headers["X-Forwarded-For"] = $"203.0.113.{attempt + 1}";

            Assert.True(limiter
                .AttemptAcquire(context)
                .IsAcquired);
        }

        var spoofed = LoginContext("192.0.2.1");
        spoofed.Request.Headers["X-Forwarded-For"] = "203.0.113.200";

        Assert.False(limiter
            .AttemptAcquire(spoofed)
            .IsAcquired);
    }

    [Fact]
    public void LoginRateLimiter_OtherEndpoints_AreUnlimited()
    {
        using var limiter = LoginRateLimiter.Create();

        var unrouted = new DefaultHttpContext();
        unrouted.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");

        var routed = new DefaultHttpContext();
        routed.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
        routed.SetEndpoint(new(null, EndpointMetadataCollection.Empty, "other"));

        for (var attempt = 0; attempt < 500; attempt++)
        {
            Assert.True(limiter
                .AttemptAcquire(unrouted)
                .IsAcquired);

            Assert.True(limiter
                .AttemptAcquire(routed)
                .IsAcquired);
        }

        // Those requests spent nothing of the login limit.
        Assert.True(limiter
            .AttemptAcquire(LoginContext("192.0.2.1"))
            .IsAcquired);
    }

    private const string ValidHashMarker = "<valid-hash>";

    private static IConfiguration Configuration(string? username, string? passwordHash, string? allowedHosts) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [CleanarrAuthConfiguration.UsernameKey] = username,
                [CleanarrAuthConfiguration.PasswordHashKey] = passwordHash,
                [CleanarrAuthConfiguration.AllowedHostsKey] = allowedHosts,
            })
            .Build();

    /// <summary>Builds a V3 hash at every accepted minimum, with one field changed by the caller.</summary>
    private static string ForgeHash(
        byte marker = 0x01,
        uint prf = 2,
        uint iterations = AdminPasswordHash.MinimumIterations,
        int saltLength = 16,
        int subkeyLength = 32,
        uint? declaredSaltLength = null)
    {
        var bytes = new byte[13 + saltLength + subkeyLength];
        bytes[0] = marker;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(1), prf);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(5), iterations);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(9), declaredSaltLength ?? (uint)saltLength);

        return Convert.ToBase64String(bytes);
    }

    private static IHost HostWithFilter(params string[] allowedHosts) =>
        new HostBuilder()
            .ConfigureServices(services =>
                services.Configure<HostFilteringOptions>(options => options.AllowedHosts = allowedHosts))
            .Build();

    private static ClaimsPrincipal Without(ClaimsPrincipal principal, string claimType) =>
        new(new ClaimsIdentity(principal.Claims.Where(claim => claim.Type != claimType),
            CookieAuthenticationDefaults.AuthenticationScheme));

    private static ClaimsPrincipal WithExpiry(ClaimsPrincipal principal, string expiry)
    {
        var identity = Without(principal, "cleanarr:exp").Identities.Single();
        identity.AddClaim(new("cleanarr:exp", expiry));

        return new(identity);
    }

    private static DefaultHttpContext LoginContext(string address)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        context.SetEndpoint(new(null, new(new LoginEndpointMarker()), "login"));

        return context;
    }
}
