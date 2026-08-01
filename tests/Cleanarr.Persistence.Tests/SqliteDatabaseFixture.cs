namespace Cleanarr.Persistence.Tests;

/// <summary>
///     Provides an isolated, migrated SQLite database for a single test, backed by a shared in-memory
///     connection kept open for the fixture's lifetime so multiple <see cref="CleanarrDbContext" />
///     instances (as repositories create per call) see the same data, exactly like separate requests
///     against a real on-disk database would.
/// </summary>
public sealed class SqliteDatabaseFixture : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<CleanarrDbContext> _options;

    public SqliteDatabaseFixture()
    {
        _connection = new("Data Source=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<CleanarrDbContext>().UseSqlite(_connection)
            .Options;

        using var context = CreateContext();
        context.Database.Migrate();
    }

    public void Dispose() =>
        _connection.Dispose();

    public CleanarrDbContext CreateContext() =>
        new(_options);
}
