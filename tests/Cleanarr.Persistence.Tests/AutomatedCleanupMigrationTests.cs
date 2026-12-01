using System.Globalization;
using Cleanarr.Application.Deletion;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cleanarr.Persistence.Tests;

/// <summary>The design 08 <c>AddAutomatedCleanup</c> migration on a database that already holds audit rows.</summary>
public sealed class AutomatedCleanupMigrationTests
{
    private const string PreviousMigration = "20261201000715_AddMultiVolumeStorage";
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task UpgradedDatabase_ReadsExistingAuditRowsUnchangedWithNullAutomationFields()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<CleanarrDbContext>().UseSqlite(connection)
            .Options;

        var rankingRun = Guid.NewGuid();

        DeletionAuditEntry[] expected =
        [
            Legacy(Now.AddMinutes(1), DeletionAuditOutcome.Pending, true) with
            {
                Title = "Synthetic Pending",
                Ranking = new()
                {
                    RunId = rankingRun,
                    PolicyVersion = 2,
                    TotalScore = 0.5,
                },
                RevalidationPolicyVersion = 3,
            },
            Legacy(Now.AddMinutes(2), DeletionAuditOutcome.Failed, true) with
            {
                FailureCategory = DeletionFailureCategory.Timeout,
                CompletedUtc = Now.AddMinutes(2).AddSeconds(5),
            },
            Legacy(Now.AddMinutes(3), DeletionAuditOutcome.Failed, false) with
            {
                FailureCategory = DeletionFailureCategory.ServiceUnavailable,
                CompletedUtc = Now.AddMinutes(3).AddSeconds(1),
                Trigger = DeletionTrigger.Bulk,
            },
            Legacy(Now.AddMinutes(4), DeletionAuditOutcome.Deleted, true) with
            {
                MediaKind = DeletionMediaKind.Series,
                TmdbId = null,
                TvdbId = 101,
                CompletedUtc = Now.AddMinutes(4).AddSeconds(2),
            },
            Legacy(Now.AddMinutes(5), DeletionAuditOutcome.Refused, false) with
            {
                CompletedUtc = Now.AddMinutes(5),
                RefusalReasons = ["first: Synthetic reason.", "second: Synthetic reason."],
            },
        ];

        await using (var db = new CleanarrDbContext(options))
        {
            await db
                .GetService<IMigrator>()
                .MigrateAsync(PreviousMigration);
        }

        foreach (var entry in expected)
            await InsertLegacyAsync(connection, entry);

        await using (var db = new CleanarrDbContext(options))
            await db.Database.MigrateAsync();

        await using (var db = new CleanarrDbContext(options))
        {
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(5, await db.Set<DeletionAuditEntity>().CountAsync());

            Assert.All(await db
                    .Set<DeletionAuditEntity>()
                    .ToListAsync(),
                entity =>
                {
                    Assert.Null(entity.AutomationRunId);
                    Assert.Null(entity.AutomationPolicyVersion);
                });

            Assert.Empty(await db.Set<DeletionAuditReviewEntity>().ToListAsync());
        }

        var repository = new DeletionAuditRepository(new TestDbContextFactory(() => new(options)));
        var stored = await repository.GetRecentAsync(10);

        Assert.Equivalent(expected.Reverse(), stored, strict: true);
        Assert.All(stored, entry => Assert.Null(entry.Review));

        // The existing unresolved rows are visible to the new review query straight away.
        Assert.Equal([expected[0].Id, expected[1].Id],
            (await repository.GetUnresolvedSentAttemptsAsync(null)).Select(entry => entry.Id));

        // The new tables exist and start empty.
        var policy = await new MovieAutomationPolicyRepository(new TestDbContextFactory(() => new(options)),
            new FrozenClock(Now)).GetCurrentAsync();

        Assert.Equal(1, policy.Version);
        var runs = new AutomationRunRepository(new TestDbContextFactory(() => new(options)));
        Assert.Empty(await runs.GetRecentAsync(10));
    }

    private static DeletionAuditEntry Legacy(DateTimeOffset attemptedUtc, DeletionAuditOutcome outcome, bool sent) =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = 42,
            TmdbId = 603,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = attemptedUtc,
            Outcome = outcome,
            DeleteRequestSent = sent,
        };

    /// <summary>Writes a row in the schema the previous migration left, without the automation columns.</summary>
    private static async Task InsertLegacyAsync(SqliteConnection connection, DeletionAuditEntry entry)
    {
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "INSERT INTO DeletionAudits (Id, MediaKind, ManagerId, TmdbId, TvdbId, Title, Trigger, AttemptedUtc, " +
                "CompletedUtc, RankingRunId, RankingPolicyVersion, RankingTotalScore, RevalidationPolicyVersion, " +
                "Outcome, DeleteRequestSent, FailureCategory) VALUES ($id, $kind, $manager, $tmdb, $tvdb, $title, " +
                "$trigger, $attempted, $completed, $run, $policy, $score, $revalidation, $outcome, $sent, $category)";

            command.Parameters.AddWithValue("$id", Text(entry.Id));
            command.Parameters.AddWithValue("$kind", entry.MediaKind.ToString());
            command.Parameters.AddWithValue("$manager", entry.ManagerId);
            command.Parameters.AddWithValue("$tmdb", (object?)entry.TmdbId ?? DBNull.Value);
            command.Parameters.AddWithValue("$tvdb", (object?)entry.TvdbId ?? DBNull.Value);
            command.Parameters.AddWithValue("$title", (object?)entry.Title ?? DBNull.Value);
            command.Parameters.AddWithValue("$trigger", entry.Trigger.ToString());
            command.Parameters.AddWithValue("$attempted", entry.AttemptedUtc.UtcTicks);

            command.Parameters.AddWithValue("$completed",
                entry.CompletedUtc is { } completed
                    ? (object)Text(completed)
                    : DBNull.Value);

            command.Parameters.AddWithValue("$run",
                entry.Ranking is { } ranking
                    ? (object)Text(ranking.RunId)
                    : DBNull.Value);

            command.Parameters.AddWithValue("$policy", (object?)entry.Ranking?.PolicyVersion ?? DBNull.Value);
            command.Parameters.AddWithValue("$score", (object?)entry.Ranking?.TotalScore ?? DBNull.Value);
            command.Parameters.AddWithValue("$revalidation", (object?)entry.RevalidationPolicyVersion ?? DBNull.Value);
            command.Parameters.AddWithValue("$outcome", entry.Outcome.ToString());
            command.Parameters.AddWithValue("$sent", entry.DeleteRequestSent);

            command.Parameters.AddWithValue("$category",
                (object?)entry.FailureCategory?.ToString() ?? DBNull.Value);

            await command.ExecuteNonQueryAsync();
        }

        for (var position = 0; position < entry.RefusalReasons.Count; position++)
        {
            await using var reason = connection.CreateCommand();

            reason.CommandText =
                "INSERT INTO DeletionAuditReasons (AuditId, Position, Reason) VALUES ($id, $position, $reason)";

            reason.Parameters.AddWithValue("$id", Text(entry.Id));
            reason.Parameters.AddWithValue("$position", position);
            reason.Parameters.AddWithValue("$reason", entry.RefusalReasons[position]);
            await reason.ExecuteNonQueryAsync();
        }
    }

    private static string Text(Guid value) =>
        value
            .ToString()
            .ToUpperInvariant();

    private static string Text(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
}
