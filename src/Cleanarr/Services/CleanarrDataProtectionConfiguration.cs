using System.Runtime.Versioning;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace Cleanarr.Services;

/// <summary>
///     Persists the ASP.NET Core Data Protection key ring, which protects the session and antiforgery cookies, so that
///     they stay readable after a restart or an image update. The keys live in <c>data-protection-keys</c> next to the
///     SQLite database unless <c>DataProtection:KeysPath</c> names another directory. A fixed application name keeps
///     them valid when the content root changes. On Windows the keys are encrypted at rest with DPAPI; elsewhere they
///     are stored unencrypted, so the directory must be private to the application's user.
/// </summary>
public static class CleanarrDataProtectionConfiguration
{
    /// <summary>The configuration key of the key ring directory.</summary>
    public const string KeysPathKey = "DataProtection:KeysPath";

    /// <summary>The directory created next to the database when <see cref="KeysPathKey" /> is not set.</summary>
    public const string DefaultDirectoryName = "data-protection-keys";

    /// <summary>The application name every Cleanarr instance shares, whatever its content root or version.</summary>
    public const string ApplicationName = "Cleanarr";

    private const string ConnectionStringKey = "ConnectionStrings:Cleanarr";

    /// <summary>
    ///     Resolves the key ring directory and registers Data Protection on it. Nothing is written until
    ///     <see cref="EnsureCleanarrDataProtectionKeys" /> runs, so a refused configuration leaves the data directory
    ///     untouched. <c>Program.cs</c> calls this before the host is built.
    /// </summary>
    public static IServiceCollection AddCleanarrDataProtection(
        this IServiceCollection services,
        IConfiguration configuration,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var keys = new CleanarrDataProtectionKeys(ResolveKeysPath(configuration, connectionString));

        services.AddSingleton(keys);

        var dataProtection = services
            .AddDataProtection()
            .SetApplicationName(ApplicationName)
            .PersistKeysToFileSystem(new(keys.Path));

        if (OperatingSystem.IsWindows())
            dataProtection.ProtectKeysWithDpapi();

        return services;
    }

    /// <summary>
    ///     The key ring directory: <see cref="KeysPathKey" /> when set, otherwise <see cref="DefaultDirectoryName" /> in the
    ///     directory of the SQLite database file. A relative path resolves against the working directory, as SQLite
    ///     resolves the database path. Throws, naming the key, when neither gives a directory.
    /// </summary>
    public static string ResolveKeysPath(IConfiguration configuration, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var configured = configuration[KeysPathKey];

        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(configured.Trim());

        string? dataSource;
        bool inMemory;

        try
        {
            var builder = new SqliteConnectionStringBuilder(connectionString);
            dataSource = builder.DataSource;
            inMemory = builder.Mode == SqliteOpenMode.Memory;
        }
        catch (ArgumentException)
        {
            dataSource = null;
            inMemory = false;
        }

        if (inMemory ||
            string.IsNullOrWhiteSpace(dataSource) ||
            dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase) ||
            dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            dataSource.Contains("|DataDirectory|", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Cleanarr will not start: {ConnectionStringKey} does not name a plain database file path, so set {KeysPathKey} to the directory for the Data Protection keys.");

        var databaseDirectory = Path.GetDirectoryName(Path.GetFullPath(dataSource)) ??
                                throw new InvalidOperationException(
                                    $"Cleanarr will not start: the database in {ConnectionStringKey} has no parent directory, so set {KeysPathKey}.");

        return Path.Combine(databaseDirectory, DefaultDirectoryName);
    }

    /// <summary>
    ///     Creates the key ring directory if needed (mode 700 outside Windows) and proves it is writable, or stops
    ///     startup naming the directory and <see cref="KeysPathKey" />. Call after <c>Build()</c> and the other startup
    ///     checks, and before migrations, so a refused configuration writes nothing.
    /// </summary>
    public static void EnsureCleanarrDataProtectionKeys(this IHost app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var keys = app.Services.GetRequiredService<CleanarrDataProtectionKeys>();

        EnsureWritable(keys.Path);

        app
            .Services
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(CleanarrDataProtectionConfiguration))
            .LogInformation("Data Protection keys are stored in {KeysPath}.", keys.Path);
    }

    /// <summary>
    ///     Creates <paramref name="path" /> if needed and writes, flushes and deletes a probe file in it, or throws.
    ///     Outside Windows the directory's permission bits end at 700: an existing directory open to its group or others,
    ///     or missing an owner permission, is changed, and refused if it cannot be, because the keys in it are not
    ///     encrypted and Data Protection must list them. Setuid, setgid and sticky bits are left as they are.
    /// </summary>
    public static void EnsureWritable(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var probe = Path.Combine(path, $".write-test-{Guid.NewGuid():N}");

        try
        {
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(path);
            else
                EnsurePrivateDirectory(path);

            using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);

            // A real write, flushed to the device, so a full or read-only volume fails here rather than at the first key.
            stream.WriteByte(0);
            stream.Flush(true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Cleanarr will not start: the Data Protection key directory {path} cannot be created or written ({exception.Message}). Mount a data directory the application's user can write, or set {KeysPathKey}.",
                exception);
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static void EnsurePrivateDirectory(string path)
    {
        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

        const UnixFileMode Permissions = Private |
                                         UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                                         UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        Directory.CreateDirectory(path, Private);

        // Only the permission bits must be 700. Setuid, setgid and sticky are kept: a directory created in a setgid,
        // group-shared data directory inherits setgid and is 2700, which is still private.
        var mode = File.GetUnixFileMode(path);

        if ((mode & Permissions) == Private)
            return;

        try
        {
            File.SetUnixFileMode(path, (mode & ~Permissions) | Private);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Cleanarr will not start: the Data Protection key directory {path} is open to other users or not fully usable by its owner, and its permissions cannot be changed to 700 ({exception.Message}). Use a directory the application's user owns, or set {KeysPathKey}.",
                exception);
        }
    }
}

/// <summary>The resolved key ring directory, registered so the startup check uses the same path as Data Protection.</summary>
public sealed record CleanarrDataProtectionKeys(string Path);
