using System.Runtime.Versioning;
using System.Security.Claims;
using Cleanarr.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     The Data Protection key ring is kept next to the database (or in <c>DataProtection:KeysPath</c>), so a session
///     cookie issued before a restart or an image update can still be read after it.
/// </summary>
public sealed class CleanarrDataProtectionConfigurationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cleanarr-dp-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void KeysPath_DefaultsToADirectoryNextToTheDatabase()
    {
        var database = Path.Combine(_root, "data", "cleanarr.db");

        var path = CleanarrDataProtectionConfiguration.ResolveKeysPath(Configuration(), $"Data Source={database}");

        Assert.Equal(Path.Combine(_root, "data", CleanarrDataProtectionConfiguration.DefaultDirectoryName), path);
    }

    [Fact]
    public void KeysPath_ForARelativeDatabase_ResolvesAgainstTheWorkingDirectory()
    {
        var path = CleanarrDataProtectionConfiguration.ResolveKeysPath(Configuration(), "Data Source=cleanarr.db");

        Assert.Equal(Path.GetFullPath(CleanarrDataProtectionConfiguration.DefaultDirectoryName), path);
    }

    [Fact]
    public void KeysPath_Configured_OverridesTheDatabaseDirectory()
    {
        var configured = Path.Combine(_root, "keys");

        var path = CleanarrDataProtectionConfiguration.ResolveKeysPath(Configuration(configured), "Data Source=:memory:");

        Assert.Equal(configured, path);
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=shared;Mode=Memory")]
    [InlineData("Data Source=file:cleanarr.db?mode=ro")]
    [InlineData("Data Source=|DataDirectory|cleanarr.db")]
    [InlineData("")]
    public void KeysPath_WithoutAPlainDatabaseFile_ThrowsNamingTheKey(string connectionString)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            CleanarrDataProtectionConfiguration.ResolveKeysPath(Configuration(), connectionString));

        Assert.StartsWith("Cleanarr will not start", error.Message, StringComparison.Ordinal);
        Assert.Contains(CleanarrDataProtectionConfiguration.KeysPathKey, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureWritable_CreatesTheDirectoryAndLeavesNoProbe()
    {
        var path = Path.Combine(_root, "data", "keys");

        CleanarrDataProtectionConfiguration.EnsureWritable(path);

        Assert.True(Directory.Exists(path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(path));

        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, PermissionBits(path));
    }

    [Theory]
    [InlineData(0b111_111_111)]
    [InlineData(0b011_000_000)]
    public void EnsureWritable_ExistingDirectoryWithAnotherMode_IsSetTo700(int mode)
    {
        // 777 is open to others; 300 lets the owner write but not list the keys. Windows has no Unix modes.
        if (OperatingSystem.IsWindows())
            return;

        var path = Path.Combine(_root, "open-keys");
        Directory.CreateDirectory(path);
        File.SetUnixFileMode(path, (UnixFileMode)mode);

        CleanarrDataProtectionConfiguration.EnsureWritable(path);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, PermissionBits(path));
    }

    [Fact]
    public void EnsureWritable_SetgidDirectory_IsAcceptedAndKeepsSetgid()
    {
        // A data directory shared with a group as 2770 gives new subdirectories setgid on Linux, so keys land in a
        // 2700 directory. It is private and must not be refused or stripped. Windows has no Unix modes.
        if (OperatingSystem.IsWindows())
            return;

        var parent = Path.Combine(_root, "shared-data");
        Directory.CreateDirectory(parent);
        File.SetUnixFileMode(parent, (UnixFileMode)0b010_111_111_000);

        var keys = Path.Combine(parent, "keys");
        CleanarrDataProtectionConfiguration.EnsureWritable(keys);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, PermissionBits(keys));

        // An existing 2750 directory: the group bits go, setgid stays. A system may refuse setgid on a directory whose
        // group the user is not in (macOS temp directories), so the check on setgid needs it to have been set.
        var existing = Path.Combine(_root, "existing-setgid");
        Directory.CreateDirectory(existing);
        File.SetUnixFileMode(existing, (UnixFileMode)0b010_111_101_000);
        var setgid = File.GetUnixFileMode(existing).HasFlag(UnixFileMode.SetGroup);

        CleanarrDataProtectionConfiguration.EnsureWritable(existing);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, PermissionBits(existing));
        Assert.Equal(setgid, File.GetUnixFileMode(existing).HasFlag(UnixFileMode.SetGroup));
    }

    [UnsupportedOSPlatform("windows")]
    private static UnixFileMode PermissionBits(string path) => File.GetUnixFileMode(path) & (UnixFileMode)0b111_111_111;

    [Fact]
    public void EnsureWritable_WhenTheDirectoryCannotBeCreated_ThrowsNamingTheKey()
    {
        // A directory cannot be created beneath a file, on any platform and for any user, root included.
        var file = Path.Combine(_root, "not-a-directory");
        File.WriteAllText(file, "");

        var error = Assert.Throws<InvalidOperationException>(() =>
            CleanarrDataProtectionConfiguration.EnsureWritable(Path.Combine(file, "keys")));

        Assert.StartsWith("Cleanarr will not start", error.Message, StringComparison.Ordinal);
        Assert.Contains(CleanarrDataProtectionConfiguration.KeysPathKey, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SessionCookie_IssuedByOneHost_IsReadByANewHostOnTheSameDataDirectory()
    {
        var database = Path.Combine(_root, "data", "cleanarr.db");

        // Different content roots, as two image versions or two checkouts would have: the default application
        // discriminator would isolate them, and the fixed application name must not.
        string cookie;

        using (var before = BuildHost(Path.Combine(_root, "root-a"), database))
            cookie = Protect(before, "admin");

        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(_root, "data", CleanarrDataProtectionConfiguration.DefaultDirectoryName),
            "*.xml"));

        using var after = BuildHost(Path.Combine(_root, "root-b"), database);

        Assert.Equal("admin", Unprotect(after, cookie)?.Principal.Identity?.Name);
    }

    [Fact]
    public void SessionCookie_IsNotReadByAHostOnAnotherDataDirectory()
    {
        string cookie;

        using (var first = BuildHost(Path.Combine(_root, "root"), Path.Combine(_root, "one", "cleanarr.db")))
            cookie = Protect(first, "admin");

        using var other = BuildHost(Path.Combine(_root, "root"), Path.Combine(_root, "two", "cleanarr.db"));

        Assert.Null(Unprotect(other, cookie));
    }

    private static IHost BuildHost(string contentRoot, string database)
    {
        Directory.CreateDirectory(contentRoot);

        var builder = Host.CreateEmptyApplicationBuilder(new()
        {
            ContentRootPath = contentRoot,
            EnvironmentName = Environments.Production,
        });

        builder.Services.AddLogging();

        builder
            .Services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie();

        builder.Services.AddCleanarrDataProtection(builder.Configuration, $"Data Source={database}");

        var app = builder.Build();
        app.EnsureCleanarrDataProtectionKeys();

        return app;
    }

    private static ISecureDataFormat<AuthenticationTicket> TicketFormat(IHost app) =>
        app
            .Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme)
            .TicketDataFormat;

    private static string Protect(IHost app, string name) =>
        TicketFormat(app)
            .Protect(new(new(new ClaimsIdentity([new(ClaimTypes.Name, name)], CookieAuthenticationDefaults.AuthenticationScheme)),
                CookieAuthenticationDefaults.AuthenticationScheme));

    private static AuthenticationTicket? Unprotect(IHost app, string cookie) =>
        TicketFormat(app)
            .Unprotect(cookie);

    private static IConfiguration Configuration(string? keysPath = null) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(keysPath is null
                ? []
                : [KeyValuePair.Create<string, string?>(CleanarrDataProtectionConfiguration.KeysPathKey, keysPath)])
            .Build();
}
