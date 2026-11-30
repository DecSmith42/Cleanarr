using System.Globalization;
using Cleanarr.Application.Television;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cleanarr.Persistence.Tests;

/// <summary>The README X3 source-failure severity on movie and TV run failures.</summary>
public sealed class SourceFailureSeverityTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task MovieFailures_RoundTripTheirSeverity()
    {
        var repository = new RankingRunRepository(_fixture.CreateContext());
        var runId = await repository.StartRunAsync(1, Now);

        await repository.CompleteRunAsync(runId,
            Now.AddMinutes(1),
            null,
            null,
            null,
            null,
            null,
            [Failure("Seerr", SourceFailureSeverity.Informational), Failure("Tmdb", SourceFailureSeverity.Blocking)]);

        var run = await new RankingRunRepository(_fixture.CreateContext()).GetLatestAsync();

        Assert.Equal([SourceFailureSeverity.Informational, SourceFailureSeverity.Blocking],
            run!
                .Failures
                .OrderBy(f => f.Source, StringComparer.Ordinal)
                .Select(f => f.Severity));
    }

    [Fact]
    public async Task MovieFailures_OnAFailedRun_RoundTripTheirSeverity()
    {
        var repository = new RankingRunRepository(_fixture.CreateContext());
        var runId = await repository.StartRunAsync(1, Now);

        await repository.FailRunAsync(runId, Now.AddMinutes(1), [Failure("Seerr", SourceFailureSeverity.Informational)]);

        var run = await new RankingRunRepository(_fixture.CreateContext()).GetLatestAsync();

        Assert.Equal(SourceFailureSeverity.Informational, Assert.Single(run!.Failures).Severity);
    }

    [Fact]
    public async Task TvFailures_RoundTripTheirSeverity()
    {
        var store = new TvRankingRepository(new TestFactory(_fixture.CreateContext));

        var run = new RankingRunRecord
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now,
            Status = RankingRunStatus.Running,
            PolicyVersion = 1,
            Failures = [],
        };

        // A TV run references its policy version; reading the current policy creates the default row.
        await new TvPolicyRepository(new TestFactory(_fixture.CreateContext), new FrozenClock(Now)).GetCurrentAsync();
        await store.StartRunAsync(run);

        await store.CompleteRunAsync(run with
            {
                Status = RankingRunStatus.Completed,
                CompletedUtc = Now.AddMinutes(1),
                Failures =
                [
                    Failure("Seerr", SourceFailureSeverity.Informational),
                    Failure("Sonarr", SourceFailureSeverity.Blocking),
                ],
            },
            []);

        var read = await new TvRankingRepository(new TestFactory(_fixture.CreateContext)).GetLatestCompletedRunAsync();

        Assert.Equal([SourceFailureSeverity.Informational, SourceFailureSeverity.Blocking],
            read!.Failures.Select(f => f.Severity));
    }

    [Fact]
    public async Task UpgradedDatabase_ReadsEveryExistingFailureAsBlocking()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<CleanarrDbContext>().UseSqlite(connection)
            .Options;

        var movieRun = Guid.NewGuid();
        var tvRun = Guid.NewGuid();

        await using (var db = new CleanarrDbContext(options))
        {
            await db
                .GetService<IMigrator>()
                .MigrateAsync("20261130120654_AddSeerrRequestProtection");

            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO RankingRuns (Id, StartedUtc, CompletedUtc, Status, PolicyVersion) " +
                "VALUES ({0}, {1}, {1}, 'Completed', 1)",
                Text(movieRun),
                Text(Now));

            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO RankingRunSourceFailures (Id, RunId, Source, ErrorMessage, OccurredUtc) " +
                "VALUES ({0}, {1}, 'Tmdb', 'Synthetic failure.', {2})",
                Text(Guid.NewGuid()),
                Text(movieRun),
                Text(Now));

            // The TV run's policy row does not matter here; only the failure row is under test.
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");

            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO TvRuns (Id, StartedUtc, CompletedUtc, Status, PolicyVersion) " +
                "VALUES ({0}, {1}, {1}, 'Completed', 1)",
                Text(tvRun),
                Text(Now));

            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO TvRunFailures (RunId, Position, Source, ErrorMessage, OccurredUtc) " +
                "VALUES ({0}, 0, 'Sonarr', 'Synthetic failure.', {1})",
                Text(tvRun),
                Text(Now));
        }

        await using (var db = new CleanarrDbContext(options))
            await db.Database.MigrateAsync();

        await using (var db = new CleanarrDbContext(options))
        {
            Assert.Equal(["Blocking"], await db.RankingRunSourceFailures.Select(f => f.Severity).ToListAsync());
            Assert.Equal(["Blocking"], await db.Set<TvRunFailureEntity>().Select(f => f.Severity).ToListAsync());
        }

        var movie = await new RankingRunRepository(new(options)).GetLatestAsync();
        Assert.Equal(SourceFailureSeverity.Blocking, Assert.Single(movie!.Failures).Severity);
    }

    [Theory]
    [InlineData("Blocking", SourceFailureSeverity.Blocking)]
    [InlineData("Informational", SourceFailureSeverity.Informational)]
    [InlineData("informational", SourceFailureSeverity.Blocking)]
    [InlineData("", SourceFailureSeverity.Blocking)]
    [InlineData("7", SourceFailureSeverity.Blocking)]
    [InlineData("1", SourceFailureSeverity.Blocking)]
    [InlineData("Blocking, Informational", SourceFailureSeverity.Blocking)]
    [InlineData(" Informational", SourceFailureSeverity.Blocking)]
    public async Task AStoredSeverityThatIsNotAKnownName_ReadsAsBlocking(string stored, SourceFailureSeverity expected)
    {
        var repository = new RankingRunRepository(_fixture.CreateContext());
        var runId = await repository.StartRunAsync(1, Now);

        await using (var db = _fixture.CreateContext())
        {
            db.RankingRunSourceFailures.Add(new()
            {
                Id = Guid.NewGuid(),
                RunId = runId,
                Source = "Seerr",
                ErrorMessage = "Synthetic failure.",
                OccurredUtc = Now,
                Severity = stored,
            });

            await db.SaveChangesAsync();
        }

        var run = await new RankingRunRepository(_fixture.CreateContext()).GetLatestAsync();

        Assert.Equal(expected, Assert.Single(run!.Failures).Severity);
    }

    private static RankingRunSourceFailure Failure(string source, SourceFailureSeverity severity) =>
        new()
        {
            Source = source,
            ErrorMessage = "Synthetic failure.",
            OccurredUtc = Now,
            Severity = severity,
        };

    private static string Text(Guid value) =>
        value
            .ToString()
            .ToUpperInvariant();

    private static string Text(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);

    private sealed class TestFactory(Func<CleanarrDbContext> create) : IDbContextFactory<CleanarrDbContext>
    {
        public CleanarrDbContext CreateDbContext() =>
            create();

        public Task<CleanarrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(create());
    }
}
