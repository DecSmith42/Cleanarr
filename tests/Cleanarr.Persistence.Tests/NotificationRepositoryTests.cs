using Cleanarr.Application.Notifications;
using Cleanarr.Notifications;

namespace Cleanarr.Persistence.Tests;

/// <summary>The notification dispatcher's four tables (design 10 sections 5.4, 6 and 10).</summary>
public sealed class NotificationRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();

    private NotificationRepository Repository => new(new TestDbContextFactory(_fixture.CreateContext));

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task Migration_CreatesTheFourNotificationTables()
    {
        await using var db = _fixture.CreateContext();

        var tables = await db
            .Database
            .SqlQueryRaw<string>(
                "SELECT name AS Value FROM sqlite_master WHERE type = 'table' AND name LIKE 'Notification%'")
            .ToListAsync();

        Assert.Equal(["NotificationChannels", "NotificationEvents", "NotificationSends", "NotificationSettings"],
            tables.Order(StringComparer.Ordinal));

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Migration_IndexesTheEventsRunId()
    {
        await using var db = _fixture.CreateContext();

        var columns = await db
            .Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM pragma_index_info('IX_NotificationEvents_RunId')")
            .ToListAsync();

        Assert.Equal(["RunId"], columns);
    }

    [Fact]
    public async Task UniqueIndex_RefusesASecondRowForTheSameChannelAndKeyButAllowsTheOtherChannel()
    {
        await using (var db = _fixture.CreateContext())
        {
            db.Add(RawEvent(nameof(NotificationChannelKind.Telegram), "run:a"));
            await db.SaveChangesAsync();
        }

        await using (var db = _fixture.CreateContext())
        {
            db.Add(RawEvent(nameof(NotificationChannelKind.Telegram), "run:a"));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using (var db = _fixture.CreateContext())
        {
            db.Add(RawEvent(nameof(NotificationChannelKind.Webhook), "run:a"));
            await db.SaveChangesAsync();

            Assert.Equal(2, await db.Set<NotificationEventEntity>().CountAsync());
        }
    }

    [Fact]
    public async Task TryInsertEventAsync_ReturnsFalseAndChangesNothingForARecordedPair()
    {
        var sendId = Guid.NewGuid();

        Assert.True(await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "run:a",
            NotificationEventStatus.Carried,
            Now,
            sendId)));

        Assert.False(await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "run:a",
            NotificationEventStatus.Held,
            Now.AddMinutes(1))));

        Assert.True(await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Webhook,
            "run:a",
            NotificationEventStatus.Held,
            Now.AddMinutes(1))));

        var stored = Assert.Single(await Repository.GetEventsForSendAsync(sendId));
        Assert.Equal(NotificationEventStatus.Carried, stored.Status);
        Assert.Equal(Now, stored.CreatedUtc);
    }

    [Fact]
    public async Task GetRecordedEventKeysAsync_ReturnsOnlyTheKeysRecordedForTheChannel()
    {
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "run:a"));
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "control:1"));
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Webhook, "run:b"));

        var recorded = await Repository.GetRecordedEventKeysAsync(NotificationChannelKind.Telegram,
            ["run:a", "run:b", "control:1", "control:2"]);

        Assert.Equal(["control:1", "run:a"], recorded.Order(StringComparer.Ordinal));
        Assert.Empty(await Repository.GetRecordedEventKeysAsync(NotificationChannelKind.Telegram, []));
    }

    [Fact]
    public async Task GetSettingsAsync_ReturnsTheDefaultsWithNoSavedVersion()
    {
        var settings = await Repository.GetSettingsAsync();

        Assert.Same(NotificationSettings.Default, settings);
        Assert.Equal(0, settings.Version);
        Assert.Null(settings.CreatedUtc);
    }

    [Fact]
    public async Task SaveSettingsAsync_InsertsNewVersionsAndTheLatestWins()
    {
        var first = await Repository.SaveSettingsAsync(NotificationSettings.Default with
            {
                // An incoming version is ignored: every save is a new version.
                Version = 42,
                DryRunResults = true,
                IncludeTitles = true,
            },
            new(2026, 12, 7, 19, 0, 0, TimeSpan.FromHours(10)));

        Assert.Equal(1, first.Version);
        Assert.Equal(Now, first.CreatedUtc);
        Assert.Equal(TimeSpan.Zero, first.CreatedUtc!.Value.Offset);
        Assert.Equal(first, await Repository.GetSettingsAsync());

        var second = await Repository.SaveSettingsAsync(new()
            {
                RunDeleted = false,
                RunNeedsAttention = false,
                RunNeedsAttentionDryRun = true,
                RunInterrupted = false,
                RunInterruptedDryRun = true,
                AutomationPaused = false,
                AutomationResumed = false,
                AttemptsNeedReview = false,
                DryRunResults = true,
                TelegramEnabled = false,
                WebhookEnabled = false,
                IncludeTitles = true,
            },
            Now.AddHours(1));

        Assert.Equal(2, second.Version);

        var current = await Repository.GetSettingsAsync();

        Assert.Equal(new NotificationSettings
            {
                Version = 2,
                CreatedUtc = Now.AddHours(1),
                RunDeleted = false,
                RunNeedsAttention = false,
                RunNeedsAttentionDryRun = true,
                RunInterrupted = false,
                RunInterruptedDryRun = true,
                AutomationPaused = false,
                AutomationResumed = false,
                AttemptsNeedReview = false,
                DryRunResults = true,
                TelegramEnabled = false,
                WebhookEnabled = false,
                IncludeTitles = true,
            },
            current);

        // The first version's row is unchanged.
        await using var db = _fixture.CreateContext();

        var rows = await db
            .Set<NotificationSettingsEntity>()
            .AsNoTracking()
            .OrderBy(s => s.Version)
            .ToListAsync();

        Assert.Equal(2, rows.Count);
        Assert.Equal(Now, rows[0].CreatedUtc);
        Assert.True(rows[0].RunDeleted);
        Assert.True(rows[0].DryRunResults);
        Assert.True(rows[0].IncludeTitles);
        Assert.True(rows[0].TelegramEnabled);
    }

    [Fact]
    public async Task EnsureChannelAsync_WritesOnceAndReturnsTheFirstTimeAfterwards()
    {
        Assert.Equal(Now, await Repository.EnsureChannelAsync(NotificationChannelKind.Telegram, Now));

        Assert.Equal(Now,
            await Repository.EnsureChannelAsync(NotificationChannelKind.Telegram, Now.AddDays(1)));

        Assert.Equal(Now.AddHours(2),
            await Repository.EnsureChannelAsync(NotificationChannelKind.Webhook, Now.AddHours(2)));

        await using var db = _fixture.CreateContext();

        var rows = await db
            .Set<NotificationChannelEntity>()
            .AsNoTracking()
            .OrderBy(c => c.Channel)
            .ToListAsync();

        Assert.Equal([nameof(NotificationChannelKind.Telegram), nameof(NotificationChannelKind.Webhook)],
            rows.Select(c => c.Channel));

        Assert.Equal(Now, rows[0].FirstEnabledUtc);
    }

    [Fact]
    public async Task EnsureChannelAsync_ReturnsTheStoredTimeWhenAConcurrentInsertWonTheRace()
    {
        // The read finds nothing, then another caller's row makes the insert hit the primary key.
        var reads = 0;

        var racing = new NotificationRepository(new TestDbContextFactory(() =>
        {
            if (Interlocked.Increment(ref reads) == 2)
            {
                using var other = _fixture.CreateContext();

                other.Add(new NotificationChannelEntity
                {
                    Channel = nameof(NotificationChannelKind.Telegram),
                    FirstEnabledUtc = Now.AddMinutes(-5),
                });

                other.SaveChanges();
            }

            return _fixture.CreateContext();
        }));

        Assert.Equal(Now.AddMinutes(-5), await racing.EnsureChannelAsync(NotificationChannelKind.Telegram, Now));
    }

    [Fact]
    public async Task InsertSendAsync_RoundTripsEveryField()
    {
        var send = Send(NotificationChannelKind.Webhook, Now.AddMinutes(-10)) with
        {
            Kind = NotificationKind.Digest,
            Status = NotificationSendStatus.Failed,
            Attempts = 2,
            FailureCategory = NotificationFailureCategory.Tls,
            HttpStatus = 502,
            NextAttemptUtc = new DateTimeOffset(2026, 12, 7, 18, 59, 0, TimeSpan.FromHours(10)),
            SettingsVersion = 7,
        };

        await Repository.InsertSendAsync(send);

        var due = Assert.Single(await Repository.GetDueRetriesAsync(NotificationChannelKind.Webhook, Now, 3, Now.AddDays(-1)));

        Assert.Equal(send, due);
        Assert.Equal(TimeSpan.Zero, due.NextAttemptUtc!.Value.Offset);
        Assert.Equal(TimeSpan.Zero, due.CreatedUtc.Offset);
    }

    [Fact]
    public async Task CompleteSendAsync_WritesTheResultOnlyWhilePending()
    {
        var send = Send(NotificationChannelKind.Telegram, Now);
        await Repository.InsertSendAsync(send);

        Assert.True(await Repository.CompleteSendAsync(send.Id,
            new(NotificationSendStatus.Failed, NotificationFailureCategory.Rejected, 403, null)));

        var stored = await ReadSendAsync(send.Id);
        Assert.Equal(nameof(NotificationSendStatus.Failed), stored.Status);
        Assert.Equal(nameof(NotificationFailureCategory.Rejected), stored.FailureCategory);
        Assert.Equal(403, stored.HttpStatus);
        Assert.Null(stored.NextAttemptUtc);

        Assert.False(await Repository.CompleteSendAsync(send.Id, new(NotificationSendStatus.Sent, null, 200, null)));
        Assert.Equal(nameof(NotificationSendStatus.Failed), (await ReadSendAsync(send.Id)).Status);

        Assert.False(await Repository.CompleteSendAsync(Guid.NewGuid(),
            new(NotificationSendStatus.Sent, null, 200, null)));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Repository.CompleteSendAsync(send.Id,
            new(NotificationSendStatus.Pending, null, null, null)));
    }

    [Fact]
    public async Task TryClaimRetryAsync_OnlyOneOfTwoClaimsWithTheSameReadAttemptsSucceeds()
    {
        var send = await InsertRetryableAsync(NotificationChannelKind.Telegram, Now.AddMinutes(-5), Now);

        // Two ticks read the same row; the second claim's conditional UPDATE finds it already taken. (The fixture's one
        // in-memory connection cannot run the two statements truly at once.)
        Assert.True(await Repository.TryClaimRetryAsync(send.Id, 1, Now.AddMinutes(1)));
        Assert.False(await Repository.TryClaimRetryAsync(send.Id, 1, Now.AddMinutes(2)));

        var stored = await ReadSendAsync(send.Id);
        Assert.Equal(nameof(NotificationSendStatus.Pending), stored.Status);
        Assert.Equal(2, stored.Attempts);
        Assert.Null(stored.NextAttemptUtc);
        Assert.Null(stored.FailureCategory);
        Assert.Null(stored.HttpStatus);
        Assert.Equal(Now.AddMinutes(1), stored.LastAttemptUtc);
    }

    [Fact]
    public async Task TryClaimRetryAsync_FailsWithAStaleAttemptCountOrNoNextAttempt()
    {
        var send = await InsertRetryableAsync(NotificationChannelKind.Telegram, Now.AddMinutes(-5), Now);

        Assert.False(await Repository.TryClaimRetryAsync(send.Id, 2, Now));
        Assert.False(await Repository.TryClaimRetryAsync(send.Id, 0, Now));
        Assert.Equal(nameof(NotificationSendStatus.Failed), (await ReadSendAsync(send.Id)).Status);

        // A final failure has no next attempt and is never claimed.
        var final = Send(NotificationChannelKind.Telegram, Now);
        await Repository.InsertSendAsync(final);

        await Repository.CompleteSendAsync(final.Id,
            new(NotificationSendStatus.Failed, NotificationFailureCategory.Unknown, null, null));

        Assert.False(await Repository.TryClaimRetryAsync(final.Id, 1, Now));

        // A pending send is not claimed either.
        var pending = Send(NotificationChannelKind.Telegram, Now);
        await Repository.InsertSendAsync(pending);
        Assert.False(await Repository.TryClaimRetryAsync(pending.Id, 1, Now));

        // After a claim and a second retryable failure, the new count claims again.
        Assert.True(await Repository.TryClaimRetryAsync(send.Id, 1, Now.AddMinutes(1)));

        await Repository.CompleteSendAsync(send.Id,
            new(NotificationSendStatus.Failed, NotificationFailureCategory.Unreachable, null, Now.AddMinutes(2)));

        Assert.False(await Repository.TryClaimRetryAsync(send.Id, 1, Now.AddMinutes(3)));
        Assert.True(await Repository.TryClaimRetryAsync(send.Id, 2, Now.AddMinutes(3)));
        Assert.Equal(3, (await ReadSendAsync(send.Id)).Attempts);
    }

    [Fact]
    public async Task GetDueRetriesAsync_RespectsDueTimeMaxAttemptsStatusAndChannelOldestFirst()
    {
        var dueLater = await InsertRetryableAsync(NotificationChannelKind.Telegram, Now.AddMinutes(-5), Now);
        var dueOlder = await InsertRetryableAsync(NotificationChannelKind.Telegram, Now.AddMinutes(-9), Now);

        // Due exactly now is due.
        var dueExactly = await InsertRetryableAsync(NotificationChannelKind.Telegram, Now.AddMinutes(-7), Now);
        await InsertRetryableAsync(NotificationChannelKind.Telegram, Now.AddMinutes(-8), Now.AddSeconds(1));
        await InsertRetryableAsync(NotificationChannelKind.Webhook, Now.AddMinutes(-10), Now);

        // The third attempt has failed: no more attempts.
        var exhausted = Send(NotificationChannelKind.Telegram, Now.AddMinutes(-20)) with
        {
            Status = NotificationSendStatus.Failed,
            Attempts = 3,
            FailureCategory = NotificationFailureCategory.Unreachable,
            NextAttemptUtc = Now.AddMinutes(-1),
        };

        await Repository.InsertSendAsync(exhausted);

        // Final and sent sends have no next attempt.
        var final = Send(NotificationChannelKind.Telegram, Now.AddMinutes(-30));
        await Repository.InsertSendAsync(final);
        await Repository.CompleteSendAsync(final.Id, new(NotificationSendStatus.Sent, null, 200, null));

        var due = await Repository.GetDueRetriesAsync(NotificationChannelKind.Telegram, Now, 3, Now.AddDays(-1));

        Assert.Equal([dueOlder.Id, dueExactly.Id, dueLater.Id], due.Select(s => s.Id));
        Assert.All(due, s => Assert.Equal(NotificationFailureCategory.Unreachable, s.FailureCategory));

        Assert.Equal([exhausted.Id, dueOlder.Id, dueExactly.Id, dueLater.Id],
            (await Repository.GetDueRetriesAsync(NotificationChannelKind.Telegram, Now, 4, Now.AddDays(-1))).Select(s => s.Id));

        Assert.Empty(await Repository.GetDueRetriesAsync(NotificationChannelKind.Telegram, Now, 1, Now.AddDays(-1)));

        Assert.Single(await Repository.GetDueRetriesAsync(NotificationChannelKind.Webhook, Now, 3, Now.AddDays(-1)));
    }

    [Fact]
    public async Task ClaimHeldEventsAsync_TheFirstClaimGetsEveryHeldRowAndTheSecondNone()
    {
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "run:a",
            NotificationEventStatus.Held));

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "control:1",
            NotificationEventStatus.Held,
            Now.AddMinutes(1)));

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Webhook,
            "run:a",
            NotificationEventStatus.Held));

        var earlierSend = Guid.NewGuid();

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "run:b",
            NotificationEventStatus.Carried,
            Now,
            earlierSend));

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "run:c",
            NotificationEventStatus.Expired));

        Assert.True(await Repository.HasHeldEventsAsync(NotificationChannelKind.Telegram));

        var firstSend = Guid.NewGuid();
        var secondSend = Guid.NewGuid();

        var first = await Repository.ClaimHeldEventsAsync(NotificationChannelKind.Telegram, firstSend);
        var second = await Repository.ClaimHeldEventsAsync(NotificationChannelKind.Telegram, secondSend);

        Assert.Equal(["run:a", "control:1"], first.Select(e => e.EventKey));

        Assert.All(first,
            e =>
            {
                Assert.Equal(NotificationEventStatus.Carried, e.Status);
                Assert.Equal(firstSend, e.SendId);
                Assert.Equal(NotificationChannelKind.Telegram, e.Channel);
            });

        Assert.Empty(second);
        Assert.False(await Repository.HasHeldEventsAsync(NotificationChannelKind.Telegram));

        // The other channel's held row is untouched, and so is the row an earlier send carried.
        Assert.True(await Repository.HasHeldEventsAsync(NotificationChannelKind.Webhook));
        Assert.Equal(["run:b"], (await Repository.GetEventsForSendAsync(earlierSend)).Select(e => e.EventKey));
        Assert.Equal(["run:a", "control:1"], (await Repository.GetEventsForSendAsync(firstSend)).Select(e => e.EventKey));
    }

    [Fact]
    public async Task FailStalePendingSendsAsync_FailsOnlyPendingSendsOlderThanTheCutoff()
    {
        var stale = Send(NotificationChannelKind.Telegram, Now.AddMinutes(-10)) with
        {
            LastAttemptUtc = Now.AddMinutes(-6),
        };

        var fresh = Send(NotificationChannelKind.Telegram, Now.AddMinutes(-10)) with
        {
            LastAttemptUtc = Now.AddMinutes(-5),
        };

        var staleWebhook = Send(NotificationChannelKind.Webhook, Now.AddMinutes(-20)) with
        {
            LastAttemptUtc = Now.AddMinutes(-20),
        };

        await Repository.InsertSendAsync(stale);
        await Repository.InsertSendAsync(fresh);
        await Repository.InsertSendAsync(staleWebhook);

        var sent = Send(NotificationChannelKind.Telegram, Now.AddMinutes(-30));
        await Repository.InsertSendAsync(sent);
        await Repository.CompleteSendAsync(sent.Id, new(NotificationSendStatus.Sent, null, 200, null));

        var retryable = await InsertRetryableAsync(NotificationChannelKind.Telegram, Now.AddMinutes(-30), Now);

        Assert.Equal(2, await Repository.FailStalePendingSendsAsync(Now.AddMinutes(-5)));

        foreach (var id in new[] { stale.Id, staleWebhook.Id })
        {
            var stored = await ReadSendAsync(id);
            Assert.Equal(nameof(NotificationSendStatus.Failed), stored.Status);
            Assert.Equal(nameof(NotificationFailureCategory.Unknown), stored.FailureCategory);
            Assert.Null(stored.NextAttemptUtc);
        }

        Assert.Equal(nameof(NotificationSendStatus.Pending), (await ReadSendAsync(fresh.Id)).Status);
        Assert.Equal(nameof(NotificationSendStatus.Sent), (await ReadSendAsync(sent.Id)).Status);

        var untouched = await ReadSendAsync(retryable.Id);
        Assert.Equal(nameof(NotificationFailureCategory.Unreachable), untouched.FailureCategory);
        Assert.Equal(Now, untouched.NextAttemptUtc);
    }

    [Fact]
    public async Task CountSendsSinceAsync_CountsOneChannelsSendsCreatedAtOrAfterTheTime()
    {
        await Repository.InsertSendAsync(Send(NotificationChannelKind.Telegram, Now.AddMinutes(-61)));
        await Repository.InsertSendAsync(Send(NotificationChannelKind.Telegram, Now.AddMinutes(-60)));
        await Repository.InsertSendAsync(Send(NotificationChannelKind.Telegram, Now));
        await Repository.InsertSendAsync(Send(NotificationChannelKind.Webhook, Now));

        // Every status counts: a failed send was still a request.
        var failed = Send(NotificationChannelKind.Telegram, Now.AddMinutes(-1));
        await Repository.InsertSendAsync(failed);

        await Repository.CompleteSendAsync(failed.Id,
            new(NotificationSendStatus.Failed, NotificationFailureCategory.RateLimited, 429, null));

        Assert.Equal(3, await Repository.CountSendsSinceAsync(NotificationChannelKind.Telegram, Now.AddMinutes(-60)));
        Assert.Equal(1, await Repository.CountSendsSinceAsync(NotificationChannelKind.Webhook, Now.AddMinutes(-60)));
        Assert.Equal(0, await Repository.CountSendsSinceAsync(NotificationChannelKind.Telegram, Now.AddSeconds(1)));
    }

    [Fact]
    public async Task CountSendsSinceAsync_CountsTheRetriesOfSendsLastTriedSinceTheTime()
    {
        // Created before the window but retried twice inside it: two requests.
        var retried = Send(NotificationChannelKind.Telegram, Now.AddMinutes(-61)) with
        {
            LastAttemptUtc = Now.AddMinutes(-1),
            Attempts = 3,
        };

        // Created and retried inside it: three requests.
        var recent = Send(NotificationChannelKind.Telegram, Now.AddMinutes(-5)) with
        {
            LastAttemptUtc = Now.AddMinutes(-3),
            Attempts = 3,
        };

        // Last tried before it: none.
        var old = Send(NotificationChannelKind.Telegram, Now.AddMinutes(-70)) with
        {
            LastAttemptUtc = Now.AddMinutes(-65),
            Attempts = 2,
        };

        await Repository.InsertSendAsync(retried);
        await Repository.InsertSendAsync(recent);
        await Repository.InsertSendAsync(old);

        Assert.Equal(5, await Repository.CountSendsSinceAsync(NotificationChannelKind.Telegram, Now.AddMinutes(-60)));
        Assert.Equal(0, await Repository.CountSendsSinceAsync(NotificationChannelKind.Webhook, Now.AddMinutes(-60)));
    }

    [Fact]
    public async Task GetDueRetriesAsync_SkipsSendsCreatedBeforeTheGivenTime()
    {
        await InsertRetryableAsync(NotificationChannelKind.Telegram, Now.AddDays(-3), Now.AddDays(-2));
        var recent = await InsertRetryableAsync(NotificationChannelKind.Telegram, Now.AddHours(-1), Now);

        var due = await Repository.GetDueRetriesAsync(NotificationChannelKind.Telegram, Now, 3, Now.AddDays(-1));

        Assert.Equal([recent.Id], due.Select(s => s.Id));
    }

    [Fact]
    public async Task ApplyRetentionAsync_KeepsAnOldResolvedEventThatAKeptSendStillCarries()
    {
        var recentSend = Send(NotificationChannelKind.Telegram, Now);
        await Repository.InsertSendAsync(recentSend);

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "unresolved:carried",
            NotificationEventStatus.Carried,
            Now.AddDays(-1),
            recentSend.Id));

        var none = new HashSet<string>(StringComparer.Ordinal);

        Assert.Equal(new(0, 0, 0), await Repository.ApplyRetentionAsync(Now, none, 500));
        Assert.Equal(["unresolved:carried"], (await EventRowsAsync()).Select(e => e.EventKey));
    }

    [Fact]
    public async Task ApplyRetentionAsync_DeletesOldSendsWithTheirRunControlAndTestEventsAndDetachesUnresolvedOnes()
    {
        var cutoff = Now;
        var old = Now.AddDays(-1);

        var oldSend = Send(NotificationChannelKind.Telegram, old);
        var newSend = Send(NotificationChannelKind.Telegram, Now.AddMinutes(1));
        await Repository.InsertSendAsync(oldSend);
        await Repository.InsertSendAsync(newSend);

        await InsertCarriedAsync(oldSend.Id, old, "run:a", "control:1", "test:x", "unresolved:u1");

        // A digest sent after the cutoff carries events created before it; they stay with their send.
        await InsertCarriedAsync(newSend.Id, old, "run:b", "unresolved:u2");

        var result = await Repository.ApplyRetentionAsync(cutoff, null, 500);

        Assert.Equal(new(1, 3, 1), result);
        Assert.Equal([newSend.Id], await SendIdsAsync());

        var rows = await EventRowsAsync();
        Assert.Equal(["unresolved:u1", "run:b", "unresolved:u2"], rows.Select(e => e.EventKey));

        // The unresolved row kept past its send has no send.
        Assert.Null(rows.Single(e => e.EventKey == "unresolved:u1").SendId);
        Assert.Equal(newSend.Id, rows.Single(e => e.EventKey == "unresolved:u2").SendId);
        Assert.Equal(newSend.Id, rows.Single(e => e.EventKey == "run:b").SendId);
    }

    [Fact]
    public async Task ApplyRetentionAsync_DeletesOldExpiredEventsOnly()
    {
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "run:old",
            NotificationEventStatus.Expired,
            Now.AddSeconds(-1)));

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Webhook,
            "control:5",
            NotificationEventStatus.Expired,
            Now.AddDays(-100)));

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "run:new",
            NotificationEventStatus.Expired,
            Now));

        Assert.Equal(new(0, 2, 0), await Repository.ApplyRetentionAsync(Now, null, 500));
        Assert.Equal(["run:new"], (await EventRowsAsync()).Select(e => e.EventKey));
    }

    [Fact]
    public async Task ApplyRetentionAsync_KeepsUnresolvedRowsStillUnresolvedOrWhenTheSetCouldNotBeRead()
    {
        var old = Now.AddDays(-1);

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "unresolved:resolved",
            NotificationEventStatus.Carried,
            old));

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Webhook,
            "unresolved:still",
            NotificationEventStatus.Carried,
            old));

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "unresolved:recent",
            NotificationEventStatus.Carried,
            Now));

        // With no unresolved set, every unresolved row stays.
        Assert.Equal(new(0, 0, 0), await Repository.ApplyRetentionAsync(Now, null, 500));
        Assert.Equal(3, (await EventRowsAsync()).Count);

        var still = new HashSet<string>(StringComparer.Ordinal)
        {
            "unresolved:still",
        };

        Assert.Equal(new(0, 1, 0), await Repository.ApplyRetentionAsync(Now, still, 500));

        Assert.Equal(["unresolved:still", "unresolved:recent"],
            (await EventRowsAsync()).Select(e => e.EventKey));

        // An empty set means nothing is unresolved: an old row goes, a recent one stays.
        Assert.Equal(new(0, 1, 0),
            await Repository.ApplyRetentionAsync(Now, new HashSet<string>(StringComparer.Ordinal), 500));

        Assert.Equal(["unresolved:recent"], (await EventRowsAsync()).Select(e => e.EventKey));
    }

    [Fact]
    public async Task ApplyRetentionAsync_NeverDeletesAHeldRow()
    {
        var old = Now.AddDays(-200);
        var oldSend = Send(NotificationChannelKind.Telegram, old);
        await Repository.InsertSendAsync(oldSend);

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "unresolved:held",
            NotificationEventStatus.Held,
            old));

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "run:held",
            NotificationEventStatus.Held,
            old));

        // A held row never names a send, but even one that did is not deleted with it.
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "control:9",
            NotificationEventStatus.Held,
            old,
            oldSend.Id));

        var result = await Repository.ApplyRetentionAsync(Now, new HashSet<string>(StringComparer.Ordinal), 500);

        Assert.Equal(new(1, 0, 0), result);

        Assert.Equal(["unresolved:held", "run:held", "control:9"],
            (await EventRowsAsync()).Select(e => e.EventKey));

        Assert.True(await Repository.HasHeldEventsAsync(NotificationChannelKind.Telegram));
    }

    [Fact]
    public async Task ApplyRetentionAsync_RemovesAtMostTheBatchSizePerRuleOldestFirst()
    {
        var old = Now.AddDays(-1);
        var sends = new List<NotificationSendRecord>();

        for (var i = 0; i < 3; i++)
        {
            var send = Send(NotificationChannelKind.Telegram, old.AddMinutes(-i));
            sends.Add(send);
            await Repository.InsertSendAsync(send);

            await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
                $"run:expired{i}",
                NotificationEventStatus.Expired,
                old));

            await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
                $"unresolved:resolved{i}",
                NotificationEventStatus.Carried,
                old));
        }

        var none = new HashSet<string>(StringComparer.Ordinal);

        Assert.Equal(new(2, 4, 0), await Repository.ApplyRetentionAsync(Now, none, 2));

        // The newest of the three sends is the one left.
        Assert.Equal([sends[0].Id], await SendIdsAsync());
        Assert.Equal(["run:expired2", "unresolved:resolved2"], (await EventRowsAsync()).Select(e => e.EventKey));

        Assert.Equal(new(1, 2, 0), await Repository.ApplyRetentionAsync(Now, none, 2));
        Assert.Empty(await SendIdsAsync());
        Assert.Empty(await EventRowsAsync());

        Assert.Equal(new(0, 0, 0), await Repository.ApplyRetentionAsync(Now, none, 2));
    }

    [Fact]
    public async Task ApplyRetentionAsync_RowsThatMustStayNeverFillTheUnresolvedBatch()
    {
        var old = Now.AddDays(-1);
        var still = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < 3; i++)
        {
            still.Add($"unresolved:still{i}");

            await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
                $"unresolved:still{i}",
                NotificationEventStatus.Carried,
                old));
        }

        for (var i = 0; i < 2; i++)
            await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
                $"unresolved:resolved{i}",
                NotificationEventStatus.Carried,
                old));

        Assert.Equal(new(0, 2, 0), await Repository.ApplyRetentionAsync(Now, still, 2));

        Assert.Equal(["unresolved:still0", "unresolved:still1", "unresolved:still2"],
            (await EventRowsAsync()).Select(e => e.EventKey));
    }

    private async Task<NotificationSendRecord> InsertRetryableAsync(
        NotificationChannelKind channel,
        DateTimeOffset createdUtc,
        DateTimeOffset nextAttemptUtc)
    {
        var send = Send(channel, createdUtc);
        await Repository.InsertSendAsync(send);

        Assert.True(await Repository.CompleteSendAsync(send.Id,
            new(NotificationSendStatus.Failed, NotificationFailureCategory.Unreachable, null, nextAttemptUtc)));

        return send;
    }

    private async Task InsertCarriedAsync(Guid sendId, DateTimeOffset createdUtc, params string[] keys)
    {
        foreach (var key in keys)
            Assert.True(await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
                key,
                NotificationEventStatus.Carried,
                createdUtc,
                sendId)));
    }

    private async Task<NotificationSendEntity> ReadSendAsync(Guid id)
    {
        await using var db = _fixture.CreateContext();

        return await db
            .Set<NotificationSendEntity>()
            .AsNoTracking()
            .SingleAsync(s => s.Id == id);
    }

    private async Task<List<Guid>> SendIdsAsync()
    {
        await using var db = _fixture.CreateContext();

        return await db
            .Set<NotificationSendEntity>()
            .AsNoTracking()
            .Select(s => s.Id)
            .ToListAsync();
    }

    private async Task<List<NotificationEventEntity>> EventRowsAsync()
    {
        await using var db = _fixture.CreateContext();

        return await db
            .Set<NotificationEventEntity>()
            .AsNoTracking()
            .OrderBy(e => e.Sequence)
            .ToListAsync();
    }

    [Fact]
    public async Task GetRecentSendsAsync_ReturnsTheNewestSendsOfEveryChannel_UpToTheLimit()
    {
        var oldest = Send(NotificationChannelKind.Telegram, Now.AddHours(-3));
        var middle = Send(NotificationChannelKind.Webhook, Now.AddHours(-2));
        var newest = Send(NotificationChannelKind.Telegram, Now.AddHours(-1));

        foreach (var send in new[] { middle, newest, oldest })
            await Repository.InsertSendAsync(send);

        Assert.Equal([newest.Id, middle.Id],
            (await Repository.GetRecentSendsAsync(2)).Select(send => send.Id));

        Assert.Equal([newest.Id, middle.Id, oldest.Id],
            (await Repository.GetRecentSendsAsync(50)).Select(send => send.Id));
    }

    [Fact]
    public async Task GetEventsForSendsAsync_ReturnsOnlyTheRowsTheGivenSendsCarried()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "run:a", sendId: first));
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "run:b", sendId: second));
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "run:c", sendId: Guid.NewGuid()));
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "run:d", NotificationEventStatus.Held));

        Assert.Equal(["run:a", "run:b"],
            (await Repository.GetEventsForSendsAsync([first, second])).Select(row => row.EventKey));

        Assert.Empty(await Repository.GetEventsForSendsAsync([]));
    }

    [Fact]
    public async Task GetUnsentEventsAsync_ReturnsHeldAndExpiredRows_NewestFirst()
    {
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "run:a", NotificationEventStatus.Expired));
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram,
            "run:b",
            NotificationEventStatus.Carried,
            sendId: Guid.NewGuid()));
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Webhook, "run:c", NotificationEventStatus.Held));
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "control:7", NotificationEventStatus.Held));

        Assert.Equal(["control:7", "run:c", "run:a"],
            (await Repository.GetUnsentEventsAsync(50)).Select(row => row.EventKey));

        Assert.Equal(["control:7"], (await Repository.GetUnsentEventsAsync(1)).Select(row => row.EventKey));
    }

    [Fact]
    public async Task GetLatestSendAsync_ReturnsTheNewestSendOfTheChannelAmongTheKinds()
    {
        var olderRun = Send(NotificationChannelKind.Telegram, Now.AddHours(-2));
        var test = Send(NotificationChannelKind.Telegram, Now.AddHours(-1)) with { Kind = NotificationKind.Test };
        var webhookRun = Send(NotificationChannelKind.Webhook, Now);

        foreach (var send in new[] { olderRun, test, webhookRun })
            await Repository.InsertSendAsync(send);

        Assert.Equal(olderRun.Id,
            (await Repository.GetLatestSendAsync(NotificationChannelKind.Telegram,
                [NotificationKind.RunDeleted, NotificationKind.DryRunResults]))?.Id);

        Assert.Equal(test.Id,
            (await Repository.GetLatestSendAsync(NotificationChannelKind.Telegram, [NotificationKind.Test]))?.Id);

        Assert.Null(await Repository.GetLatestSendAsync(NotificationChannelKind.Webhook, [NotificationKind.Test]));
        Assert.Null(await Repository.GetLatestSendAsync(NotificationChannelKind.Telegram, []));
    }

    [Fact]
    public async Task GetLatestRunSendAsync_CountsADigest_OnlyWhileItCarriedARun()
    {
        NotificationKind[] runKinds = [NotificationKind.RunDeleted, NotificationKind.RunNeedsAttention];

        var runSend = Send(NotificationChannelKind.Telegram, Now.AddHours(-3));
        var runDigest = Send(NotificationChannelKind.Telegram, Now.AddHours(-2)) with { Kind = NotificationKind.Digest };
        var controlDigest = Send(NotificationChannelKind.Telegram, Now.AddHours(-1)) with { Kind = NotificationKind.Digest };
        var emptyDigest = Send(NotificationChannelKind.Telegram, Now) with { Kind = NotificationKind.Digest };
        var webhookDigest = Send(NotificationChannelKind.Webhook, Now) with { Kind = NotificationKind.Digest };

        foreach (var send in new[] { runSend, runDigest, controlDigest, emptyDigest, webhookDigest })
            await Repository.InsertSendAsync(send);

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "run:a", sendId: runSend.Id) with
        {
            RunId = Guid.NewGuid(),
        });

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "control:1", sendId: runDigest.Id));
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "run:b", sendId: runDigest.Id) with
        {
            RunId = Guid.NewGuid(),
        });

        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Telegram, "control:2", sendId: controlDigest.Id));

        // A run event of another send does not make the webhook's digest a run send.
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Webhook, "control:3", sendId: webhookDigest.Id));
        await Repository.TryInsertEventAsync(Event(NotificationChannelKind.Webhook, "run:c", sendId: runSend.Id) with
        {
            RunId = Guid.NewGuid(),
        });

        // The newer digests carried no run, so the digest that carried one is the latest run send.
        Assert.Equal(runDigest.Id,
            (await Repository.GetLatestRunSendAsync(NotificationChannelKind.Telegram, runKinds))?.Id);

        // A run-kind send newer than every digest is still the latest.
        var newerRunSend = Send(NotificationChannelKind.Telegram, Now.AddMinutes(1)) with
        {
            Kind = NotificationKind.RunNeedsAttention,
        };

        await Repository.InsertSendAsync(newerRunSend);

        Assert.Equal(newerRunSend.Id,
            (await Repository.GetLatestRunSendAsync(NotificationChannelKind.Telegram, runKinds))?.Id);

        Assert.Null(await Repository.GetLatestRunSendAsync(NotificationChannelKind.Webhook, runKinds));

        // With no run kinds, only a digest that carried a run counts.
        Assert.Equal(runDigest.Id, (await Repository.GetLatestRunSendAsync(NotificationChannelKind.Telegram, []))?.Id);
    }

    private static NotificationSendRecord Send(NotificationChannelKind channel, DateTimeOffset createdUtc) =>
        new()
        {
            Id = Guid.NewGuid(),
            Channel = channel,
            Kind = NotificationKind.RunDeleted,
            CreatedUtc = createdUtc,
            LastAttemptUtc = createdUtc,
            Attempts = 1,
            Status = NotificationSendStatus.Pending,
            SettingsVersion = 0,
        };

    private static NotificationEventRecord Event(
        NotificationChannelKind channel,
        string key,
        NotificationEventStatus status = NotificationEventStatus.Carried,
        DateTimeOffset? createdUtc = null,
        Guid? sendId = null) =>
        new()
        {
            Channel = channel,
            EventKey = key,
            EventKind = key.StartsWith("control:", StringComparison.Ordinal)
                ? NotificationKind.AutomationPaused
                : key.StartsWith("unresolved:", StringComparison.Ordinal)
                    ? NotificationKind.AttemptsNeedReview
                    : NotificationKind.RunDeleted,
            CreatedUtc = createdUtc ?? Now,
            Status = status,
            SendId = sendId,
        };

    private static NotificationEventEntity RawEvent(string channel, string key) =>
        new()
        {
            Channel = channel,
            EventKey = key,
            EventKind = nameof(NotificationKind.RunDeleted),
            CreatedUtc = Now,
            Status = nameof(NotificationEventStatus.Expired),
        };
}
