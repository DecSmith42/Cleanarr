namespace Cleanarr.Persistence.Tests;

/// <summary>
///     A context factory over a fixture's shared connection, because the repositories create one context per call.
/// </summary>
internal sealed class TestDbContextFactory(Func<CleanarrDbContext> create) : IDbContextFactory<CleanarrDbContext>
{
    public CleanarrDbContext CreateDbContext() =>
        create();

    public Task<CleanarrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(create());
}
