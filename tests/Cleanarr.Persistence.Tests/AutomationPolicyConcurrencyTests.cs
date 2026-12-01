using Cleanarr.Application.Automation;
using Cleanarr.Domain.Automation;

namespace Cleanarr.Persistence.Tests;

/// <summary>
///     The lazily created default policy against concurrent readers and savers. An on-disk database gives each context
///     its own connection, as separate circuits have, which the shared in-memory fixture cannot.
/// </summary>
public sealed class AutomationPolicyConcurrencyTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"cleanarr-policy-{Guid.NewGuid():N}.db");
    private readonly DbContextOptions<CleanarrDbContext> _options;

    public AutomationPolicyConcurrencyTests()
    {
        _options = new DbContextOptionsBuilder<CleanarrDbContext>()
            .UseSqlite($"Data Source={_path};Pooling=False")
            .Options;

        using var db = new CleanarrDbContext(_options);
        db.Database.Migrate();
    }

    public void Dispose()
    {
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal" })
            if (File.Exists(file))
                File.Delete(file);
    }

    [Fact]
    public async Task ConcurrentFirstReads_SaveOneDefault()
    {
        var reads = Enumerable
            .Range(0, 8)
            .Select(_ => Task.Run(() => Store().GetCurrentAsync()))
            .ToList();

        var results = await Task.WhenAll(reads);

        Assert.All(results, result => Assert.Equal(1, result.Version));

        await using var db = new CleanarrDbContext(_options);
        Assert.Equal(1, await db.Set<MovieAutomationPolicyEntity>().CountAsync());
    }

    [Fact]
    public async Task AFirstReadRacingAnExplicitSave_NeverSupersedesIt()
    {
        var read = Task.Run(() => Store().GetCurrentAsync());
        var save = Task.Run(() => Store().SaveNewVersionAsync(DryRun()));

        await Task.WhenAll(read, save);

        // Whichever commits first, the explicit save is the current version afterwards.
        var current = await Store().GetCurrentAsync();
        Assert.Equal(AutomationMode.DryRun, current.Mode);
        Assert.Equal((await save).Version, current.Version);
    }

    private MovieAutomationPolicyRepository Store() =>
        new(new TestDbContextFactory(() => new CleanarrDbContext(_options)), new FrozenClock(Now));

    private static AutomationPolicySettings DryRun() =>
        new()
        {
            Mode = AutomationMode.DryRun,
            Limits = new()
            {
                MaxItemsPerRun = 1,
                MaxBytesPerRun = 10_000,
            },
            TargetFreeBytes = 5_000,
            ApprovedRankingPolicyVersion = 1,
        };
}
