namespace Cleanarr.Persistence;

/// <summary>
///     Enables <c>dotnet ef migrations</c> tooling to construct a <see cref="CleanarrDbContext" /> without
///     depending on the Blazor host project's composition root. Not used at application runtime.
/// </summary>
public sealed class CleanarrDbContextFactory : IDesignTimeDbContextFactory<CleanarrDbContext>
{
    public CleanarrDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<CleanarrDbContext>();
        optionsBuilder.UseSqlite("Data Source=cleanarr-design.db");

        return new(optionsBuilder.Options);
    }
}
