using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;

namespace Cleanarr.Persistence.Tests;

/// <summary>
///     <see cref="DeletionAuditRepository" />'s season-attempt transitions (design 06 section 12.2), each enforced one
///     way, and the X4 unresolved-attempt rules for season rows (section 12.4).
/// </summary>
public sealed class DeletionAuditStepRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();

    private DeletionAuditRepository Repository => new(new TestFactory(_fixture.CreateContext));

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task AddWithStepsAsync_RoundTripsTheSeasonFieldsAndEveryStep()
    {
        var entry = WriteAhead() with
        {
            Title = "Synthetic Series",
            SonarrAutoUnmonitor = true,
            RecycleBinConfigured = false,
        };

        await Repository.AddWithStepsAsync(entry);

        var stored = Assert.Single(await Repository.GetRecentAsync(10));
        Assert.Equivalent(entry, stored, strict: true);
        Assert.Equal([0, 1, 2], stored.Steps.Select(step => step.Position));
    }

    public static TheoryData<string> InvalidWriteAheads =>
        new()
        {
            "sent",
            "not-pending",
            "completed",
            "no-steps",
            "step-not-planned",
            "positions-out-of-order",
            "file-step-without-file",
            "file-step-with-count",
            "unmonitor-step-without-count",
            "unmonitor-step-with-file",
            "unknown-kind",
        };

    [Theory]
    [MemberData(nameof(InvalidWriteAheads))]
    public async Task AddWithStepsAsync_RejectsAnythingButAPendingEntryWithEveryStepPlanned(string kind)
    {
        var entry = WriteAhead();

        entry = kind switch
        {
            "sent" => entry with { DeleteRequestSent = true },
            "not-pending" => entry with { Outcome = DeletionAuditOutcome.Failed },
            "completed" => entry with { CompletedUtc = Now },
            "no-steps" => entry with { Steps = [] },
            "step-not-planned" => entry with
            {
                Steps = [entry.Steps[0] with { State = DeletionStepState.Sent }, .. entry.Steps.Skip(1)],
            },
            "positions-out-of-order" => entry with { Steps = [.. entry.Steps.Reverse()] },
            "file-step-without-file" => WithStep(entry, entry.Steps[1] with { EpisodeFileId = null }),
            "file-step-with-count" => WithStep(entry, entry.Steps[1] with { EpisodeCount = 3 }),
            "unmonitor-step-without-count" => WithStep(entry, entry.Steps[0] with { EpisodeCount = 0 }),
            "unmonitor-step-with-file" => WithStep(entry, entry.Steps[0] with { EpisodeFileId = 7000 }),
            _ => WithStep(entry, entry.Steps[1] with { Kind = (DeletionStepKind)99 }),
        };

        await Assert.ThrowsAsync<ArgumentException>(() => Repository.AddWithStepsAsync(entry));
        Assert.Empty(await Repository.GetRecentAsync(10));
    }

    [Fact]
    public async Task GetRecentAsync_ReadsStoredValuesThisVersionCannotParseAsTheLeastItClaims()
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);

        await using (var db = _fixture.CreateContext())
        {
            await db.Set<DeletionAuditEntity>()
                .Where(a => a.Id == entry.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(a => a.MonitoringChoice, "FutureChoice"));

            await db.Set<DeletionAuditStepEntity>()
                .Where(s => s.AuditId == entry.Id && s.Position == 1)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(s => s.Kind, "FutureKind")
                    .SetProperty(s => s.State, "FutureState")
                    .SetProperty(s => s.FailureCategory, "FutureCategory"));
        }

        var stored = await SingleAsync();
        Assert.Null(stored.MonitoringChoice);
        Assert.Equal(DeletionStepKind.DeleteEpisodeFile, stored.Steps[1].Kind);
        Assert.Equal(DeletionStepState.Sent, stored.Steps[1].State);
        Assert.Equal(DeletionFailureCategory.Unexpected, stored.Steps[1].FailureCategory);
    }

    [Fact]
    public async Task AddAsync_RejectsAnEntryWithSteps()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Repository.AddAsync(WriteAhead()));
        Assert.Empty(await Repository.GetRecentAsync(10));
    }

    [Fact]
    public async Task MarkStepSentAsync_MovesAPlannedStepOnceAndOnlyAFileStepSetsDeleteRequestSent()
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);

        await Repository.MarkStepSentAsync(entry.Id, 0, Now.AddSeconds(1));

        var afterMonitor = await SingleAsync();
        Assert.Equal(DeletionStepState.Sent, afterMonitor.Steps[0].State);
        Assert.Equal(Now.AddSeconds(1), afterMonitor.Steps[0].UpdatedUtc);
        Assert.False(afterMonitor.DeleteRequestSent);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.MarkStepSentAsync(entry.Id, 0, Now));

        await Repository.RecordStepResultAsync(entry.Id, 0, DeletionStepState.Succeeded, null, Now.AddSeconds(2));
        await Repository.MarkStepSentAsync(entry.Id, 1, Now.AddSeconds(3));
        Assert.True((await SingleAsync()).DeleteRequestSent);

        // A later file step leaves the flag set; nothing ever clears it.
        await Repository.RecordStepResultAsync(entry.Id, 1, DeletionStepState.Succeeded, null, Now.AddSeconds(4));
        await Repository.MarkStepSentAsync(entry.Id, 2, Now.AddSeconds(5));

        var afterFiles = await SingleAsync();
        Assert.True(afterFiles.DeleteRequestSent);
        Assert.Equal(DeletionStepState.Sent, afterFiles.Steps[2].State);
    }

    [Fact]
    public async Task MarkStepSentAsync_OnACompletedEntryOrAMissingStep_ThrowsAndChangesNothing()
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.MarkStepSentAsync(entry.Id, 3, Now));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.MarkStepSentAsync(Guid.NewGuid(), 1, Now));

        await Repository.CompleteRefusedAsync(entry.Id,
            DeletionFailureCategory.ConditionsChanged,
            DeletionStepRefusals.ChangedDuringAttempt,
            Now);

        // The flag update and the step update are one transaction: a refused file step leaves neither behind.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.MarkStepSentAsync(entry.Id, 1, Now));

        var stored = await SingleAsync();
        Assert.False(stored.DeleteRequestSent);
        Assert.Equal(DeletionStepState.Planned, stored.Steps[1].State);
    }

    [Fact]
    public async Task RecordStepResultAsync_MovesOnlyASentStepAndOnlyOnce()
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repository.RecordStepResultAsync(entry.Id, 1, DeletionStepState.Succeeded, null, Now));

        await Repository.MarkStepSentAsync(entry.Id, 0, Now);

        await Repository.RecordStepResultAsync(entry.Id,
            0,
            DeletionStepState.Unknown,
            DeletionFailureCategory.Timeout,
            Now.AddSeconds(1));

        var stored = await SingleAsync();
        Assert.Equal(DeletionStepState.Unknown, stored.Steps[0].State);
        Assert.Equal(DeletionFailureCategory.Timeout, stored.Steps[0].FailureCategory);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repository.RecordStepResultAsync(entry.Id, 0, DeletionStepState.Succeeded, null, Now));

        Assert.Equal(DeletionStepState.Unknown, (await SingleAsync()).Steps[0].State);
    }

    [Theory]
    [InlineData(DeletionStepState.Planned)]
    [InlineData(DeletionStepState.Sent)]
    [InlineData(DeletionStepState.NotAttempted)]
    public async Task RecordStepResultAsync_RejectsAStateThatIsNotAResult(DeletionStepState state)
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);
        await Repository.MarkStepSentAsync(entry.Id, 0, Now);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Repository.RecordStepResultAsync(entry.Id, 0, state, null, Now));

        Assert.Equal(DeletionStepState.Sent, (await SingleAsync()).Steps[0].State);
    }

    [Fact]
    public async Task MarkStepsNotAttemptedAsync_MovesOnlyPlannedStepsFromThePositionAndThoseNeverSend()
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);
        await Repository.MarkStepSentAsync(entry.Id, 0, Now);

        var changed = await Repository.MarkStepsNotAttemptedAsync(entry.Id,
            0,
            DeletionFailureCategory.Cancelled,
            Now.AddSeconds(1));

        Assert.Equal(2, changed);

        var stored = await SingleAsync();

        Assert.Equal([DeletionStepState.Sent, DeletionStepState.NotAttempted, DeletionStepState.NotAttempted],
            stored.Steps.Select(step => step.State));

        Assert.Null(stored.Steps[0].FailureCategory);
        Assert.Equal(DeletionFailureCategory.Cancelled, stored.Steps[2].FailureCategory);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.MarkStepSentAsync(entry.Id, 1, Now));
        Assert.Equal(0, await Repository.MarkStepsNotAttemptedAsync(entry.Id, 0, null, Now));
    }

    [Fact]
    public async Task CompleteStepsAsync_RecordsTheOutcomeAndPostCheckOnce()
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);
        await SendAsync(entry.Id, 0, DeletionStepState.Succeeded);
        await SendAsync(entry.Id, 1, DeletionStepState.Succeeded);
        await SendAsync(entry.Id, 2, DeletionStepState.Succeeded);

        await Repository.CompleteStepsAsync(entry.Id, DeletionAuditOutcome.Deleted, null, new(0, 1), Now.AddMinutes(1));

        var stored = await SingleAsync();
        Assert.Equal(DeletionAuditOutcome.Deleted, stored.Outcome);
        Assert.Equal(0, stored.PostCheckRemainingFileCount);
        Assert.Equal(1, stored.PostCheckNewFileCount);
        Assert.Equal(Now.AddMinutes(1), stored.CompletedUtc);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repository.CompleteStepsAsync(entry.Id, DeletionAuditOutcome.Incomplete, null, null, Now));

        Assert.Equal(DeletionAuditOutcome.Deleted, (await SingleAsync()).Outcome);
    }

    [Theory]
    [InlineData(DeletionAuditOutcome.Pending)]
    [InlineData(DeletionAuditOutcome.Refused)]
    [InlineData(DeletionAuditOutcome.IdentityChanged)]
    public async Task CompleteStepsAsync_RejectsAnOutcomeOtherThanDeletedIncompleteOrFailed(DeletionAuditOutcome outcome)
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Repository.CompleteStepsAsync(entry.Id, outcome, null, null, Now));

        Assert.Equal(DeletionAuditOutcome.Pending, (await SingleAsync()).Outcome);
    }

    [Fact]
    public async Task CompleteStepsAsync_RejectsAnEntryWithNoSteps()
    {
        var entry = SingleRequest();
        await Repository.AddAsync(entry);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repository.CompleteStepsAsync(entry.Id, DeletionAuditOutcome.Deleted, null, null, Now));

        Assert.Equal(DeletionAuditOutcome.Pending, (await SingleAsync()).Outcome);
    }

    [Fact]
    public async Task CompleteAsync_RejectsAnEntryWithSteps()
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repository.CompleteAsync(entry.Id, DeletionAuditOutcome.Failed, null, Now));

        Assert.Equal(DeletionAuditOutcome.Pending, (await SingleAsync()).Outcome);
    }

    [Theory]
    [InlineData(DeletionAuditOutcome.Refused)]
    [InlineData(DeletionAuditOutcome.IdentityChanged)]
    [InlineData(DeletionAuditOutcome.Incomplete)]
    public async Task CompleteAsync_RejectsAnOutcomeASingleRequestCannotHave(DeletionAuditOutcome outcome)
    {
        var entry = SingleRequest();
        await Repository.AddAsync(entry);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Repository.CompleteAsync(entry.Id, outcome, null, Now));

        Assert.Equal(DeletionAuditOutcome.Pending, (await SingleAsync()).Outcome);
    }

    [Fact]
    public async Task CompleteRefusedAsync_RefusesAPendingEntryOnceWhileNoFileDeleteWasSent()
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);

        // Only the unmonitor step went out, which leaves DeleteRequestSent false.
        await SendAsync(entry.Id, 0, DeletionStepState.Succeeded);

        await Repository.CompleteRefusedAsync(entry.Id,
            DeletionFailureCategory.ConditionsChanged,
            DeletionStepRefusals.ChangedDuringAttempt,
            Now.AddMinutes(1));

        var stored = await SingleAsync();
        Assert.Equal(DeletionAuditOutcome.Refused, stored.Outcome);
        Assert.Equal(DeletionFailureCategory.ConditionsChanged, stored.FailureCategory);
        Assert.Equal([DeletionStepRefusals.ChangedDuringAttempt], stored.RefusalReasons);
        Assert.Equal(Now.AddMinutes(1), stored.CompletedUtc);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.CompleteRefusedAsync(entry.Id,
            DeletionFailureCategory.TimeLimitReached,
            DeletionStepRefusals.TimeLimit,
            Now));

        Assert.Equal([DeletionStepRefusals.ChangedDuringAttempt], (await SingleAsync()).RefusalReasons);
    }

    [Fact]
    public async Task CompleteRefusedAsync_AfterAFileDeleteWasSent_ThrowsAndAddsNoReason()
    {
        var entry = WriteAhead();
        await Repository.AddWithStepsAsync(entry);
        await SendAsync(entry.Id, 0, DeletionStepState.Succeeded);
        await SendAsync(entry.Id, 1, DeletionStepState.Succeeded);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.CompleteRefusedAsync(entry.Id,
            DeletionFailureCategory.ConditionsChanged,
            DeletionStepRefusals.ChangedDuringAttempt,
            Now));

        var stored = await SingleAsync();
        Assert.Equal(DeletionAuditOutcome.Pending, stored.Outcome);
        Assert.Empty(stored.RefusalReasons);

        await Repository.CompleteStepsAsync(entry.Id,
            DeletionAuditOutcome.Incomplete,
            DeletionFailureCategory.ConditionsChanged,
            null,
            Now);

        Assert.Equal(DeletionAuditOutcome.Incomplete, (await SingleAsync()).Outcome);
    }

    [Fact]
    public async Task CompleteRefusedAsync_RejectsAnEntryWithNoSteps()
    {
        var entry = SingleRequest() with
        {
            DeleteRequestSent = false,
        };

        await Repository.AddAsync(entry);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository.CompleteRefusedAsync(entry.Id,
            DeletionFailureCategory.ConditionsChanged,
            DeletionStepRefusals.ChangedDuringAttempt,
            Now));

        Assert.Equal(DeletionAuditOutcome.Pending, (await SingleAsync()).Outcome);
    }

    [Fact]
    public async Task UnresolvedAttempts_IncludeIncompleteAndSentFailedSeasonRowsAndATvFilterIncludesSeason()
    {
        var incomplete = await SeasonAsync(DeletionAuditOutcome.Incomplete, true);
        var failedSent = await SeasonAsync(DeletionAuditOutcome.Failed, true);
        var pendingUnsent = await SeasonAsync(DeletionAuditOutcome.Pending, false);
        await SeasonAsync(DeletionAuditOutcome.Failed, false);
        await SeasonAsync(DeletionAuditOutcome.Refused, false);
        await SeasonAsync(DeletionAuditOutcome.Deleted, true);

        var expected = new[] { incomplete, failedSent, pendingUnsent }.Order().ToList();

        Assert.Equal(expected,
            (await Repository.GetUnresolvedSentAttemptsAsync(null))
            .Select(entry => entry.Id)
            .Order());

        Assert.Equal(expected,
            (await Repository.GetUnresolvedSentAttemptsAsync(
                DeletionAttemptResolution.KindsFor(AutomationLibrary.Television)))
            .Select(entry => entry.Id)
            .Order());

        Assert.Empty(await Repository.GetUnresolvedSentAttemptsAsync(
            DeletionAttemptResolution.KindsFor(AutomationLibrary.Movies)));

        // The SQL rule and the in-memory rule agree on every row.
        foreach (var entry in await Repository.GetRecentAsync(20))
            Assert.Equal(expected.Contains(entry.Id),
                DeletionAttemptResolution.MayNeedReview(entry.Outcome, entry.DeleteRequestSent));
    }

    [Fact]
    public async Task AddReviewAsync_AcceptsAPartialReviewOfAnIncompleteSeasonRowOnce()
    {
        var incomplete = await SeasonAsync(DeletionAuditOutcome.Incomplete, true);

        await Repository.AddReviewAsync(new(incomplete, DeletionAuditResolution.ConfirmedPartial, Now.AddHours(1)));

        Assert.Empty(await Repository.GetUnresolvedSentAttemptsAsync(null));
        Assert.Equal(DeletionAuditResolution.ConfirmedPartial, (await SingleAsync()).Review?.Resolution);

        await Assert.ThrowsAsync<DeletionReviewRejectedException>(() =>
            Repository.AddReviewAsync(new(incomplete, DeletionAuditResolution.ConfirmedDeleted, Now)));
    }

    [Fact]
    public async Task AddReviewAsync_RejectsAResolvedSeasonRow()
    {
        var refused = await SeasonAsync(DeletionAuditOutcome.Refused, false);

        await Assert.ThrowsAsync<DeletionReviewRejectedException>(() =>
            Repository.AddReviewAsync(new(refused, DeletionAuditResolution.ConfirmedNotDeleted, Now)));
    }

    [Fact]
    public async Task HasDeletedIdentityAsync_ADeletedSeasonIsNotADeletedSeries()
    {
        await SeasonAsync(DeletionAuditOutcome.Deleted, true);

        Assert.False(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Series, null, 101));
        Assert.True(await Repository.HasDeletedIdentityAsync(DeletionMediaKind.Season, null, 101));
    }

    [Fact]
    public async Task GetSentSinceAsync_CountsSeasonRowsThatSentAFileDeleteOnly()
    {
        await SeasonAsync(DeletionAuditOutcome.Incomplete, true, 7);
        await SeasonAsync(DeletionAuditOutcome.Refused, false, 8);
        await SeasonAsync(DeletionAuditOutcome.Failed, false, 9);
        await SeasonAsync(DeletionAuditOutcome.Pending, false, 10);

        var changed = await Repository.GetSentSinceAsync(Now.AddMinutes(-1),
            DeletionAttemptResolution.KindsFor(AutomationLibrary.Television));

        Assert.Equal([7], changed.Completed);
        Assert.Equal([10], changed.Pending);
    }

    [Fact]
    public async Task GetLatestSeasonAttemptsAsync_WithNoSeasonRows_IsEmpty()
    {
        await Repository.AddAsync(SingleRequest() with
        {
            Outcome = DeletionAuditOutcome.Refused,
            DeleteRequestSent = false,
        });

        Assert.Empty(await Repository.GetLatestSeasonAttemptsAsync());
    }

    [Fact]
    public async Task GetLatestSeasonAttemptsAsync_ReturnsTheLatestSeasonEntryPerSeriesAndSeasonWithItsSteps()
    {
        // Series 7, season 2: an older Incomplete attempt, then a newer write-ahead.
        var older = await SeasonAsync(DeletionAuditOutcome.Incomplete, true);

        var newer = WriteAhead() with
        {
            AttemptedUtc = Now.AddMinutes(5),
        };

        await Repository.AddWithStepsAsync(newer);

        // Series 7, season 3: only a Busy refusal, which has no steps.
        var busy = SeasonRefusal(7, 3, Now.AddMinutes(1));
        await Repository.AddAsync(busy);

        // Series 8, season 2: its own latest, kept apart from series 7.
        var otherSeries = WriteAhead() with
        {
            ManagerId = 8,
            AttemptedUtc = Now.AddMinutes(-5),
        };

        await Repository.AddWithStepsAsync(otherSeries);

        // A later whole-series entry of series 7 is not a season attempt.
        await Repository.AddAsync(SingleRequest() with
        {
            AttemptedUtc = Now.AddMinutes(10),
        });

        var latest = await Repository.GetLatestSeasonAttemptsAsync();

        Assert.Equal(3, latest.Count);
        Assert.All(latest, entry => Assert.Equal(DeletionMediaKind.Season, entry.MediaKind));
        Assert.DoesNotContain(latest, entry => entry.Id == older);

        Assert.Equal([newer.Id, busy.Id, otherSeries.Id], latest.Select(entry => entry.Id));

        var latestOfSeason = latest.Single(entry => entry.Id == newer.Id);
        Assert.Equal(DeletionAuditOutcome.Pending, latestOfSeason.Outcome);
        Assert.Equal(2, latestOfSeason.SeasonNumber);
        Assert.Equal([0, 1, 2], latestOfSeason.Steps.Select(step => step.Position));
        Assert.Equal([7001, 7002], latestOfSeason.Steps.Skip(1).Select(step => step.EpisodeFileId));

        var refusal = latest.Single(entry => entry.Id == busy.Id);
        Assert.Equal(3, refusal.SeasonNumber);
        Assert.Empty(refusal.Steps);
        Assert.Equal(busy.RefusalReasons, refusal.RefusalReasons);

        Assert.Equal(3, latest.Single(entry => entry.Id == otherSeries.Id).Steps.Count);
    }

    [Fact]
    public async Task GetLatestSeasonAttemptsAsync_BreaksAnAttemptTimeTieByInsertionOrder()
    {
        var first = SeasonRefusal(7, 2, Now);
        var second = SeasonRefusal(7, 2, Now);
        var third = SeasonRefusal(7, 2, Now);

        await Repository.AddAsync(first);
        await Repository.AddAsync(second);
        await Repository.AddAsync(third);

        var latest = Assert.Single(await Repository.GetLatestSeasonAttemptsAsync());
        Assert.Equal(third.Id, latest.Id);
    }

    private static DeletionAuditEntry SeasonRefusal(int managerId, int seasonNumber, DateTimeOffset attemptedUtc) =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Season,
            ManagerId = managerId,
            TvdbId = 101,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = attemptedUtc,
            CompletedUtc = attemptedUtc,
            Outcome = DeletionAuditOutcome.Refused,
            DeleteRequestSent = false,
            SeasonNumber = seasonNumber,
            MonitoringChoice = DeletionMonitoringChoice.LeaveUnchanged,
            RefusalReasons = ["synthetic-busy: Another attempt holds the series."],
        };

    /// <summary>A season row reached through the real transitions, never written straight into its final state.</summary>
    private async Task<Guid> SeasonAsync(DeletionAuditOutcome outcome, bool fileDeleteSent, int managerId = 7)
    {
        var entry = WriteAhead() with
        {
            ManagerId = managerId,
        };

        await Repository.AddWithStepsAsync(entry);
        await SendAsync(entry.Id, 0, DeletionStepState.Succeeded);

        switch (outcome)
        {
            case DeletionAuditOutcome.Refused:
                await Repository.CompleteRefusedAsync(entry.Id,
                    DeletionFailureCategory.TimeLimitReached,
                    DeletionStepRefusals.TimeLimit,
                    Now);

                break;
            case DeletionAuditOutcome.Pending:
                if (fileDeleteSent)
                    await Repository.MarkStepSentAsync(entry.Id, 1, Now);

                break;
            case DeletionAuditOutcome.Deleted:
                await SendAsync(entry.Id, 1, DeletionStepState.Succeeded);
                await SendAsync(entry.Id, 2, DeletionStepState.Succeeded);
                await Repository.CompleteStepsAsync(entry.Id, outcome, null, new(0, 0), Now);

                break;
            case DeletionAuditOutcome.Incomplete:
                await SendAsync(entry.Id, 1, DeletionStepState.Succeeded);
                await SendAsync(entry.Id, 2, DeletionStepState.Failed);

                await Repository.CompleteStepsAsync(entry.Id,
                    outcome,
                    DeletionFailureCategory.ServiceUnavailable,
                    null,
                    Now);

                break;
            default:
                if (fileDeleteSent)
                    await SendAsync(entry.Id, 1, DeletionStepState.Failed);

                await Repository.MarkStepsNotAttemptedAsync(entry.Id, 1, DeletionFailureCategory.ServiceUnavailable, Now);

                await Repository.CompleteStepsAsync(entry.Id,
                    outcome,
                    DeletionFailureCategory.ServiceUnavailable,
                    null,
                    Now);

                break;
        }

        Assert.Equal(fileDeleteSent,
            (await Repository.GetRecentAsync(50)).Single(stored => stored.Id == entry.Id)
            .DeleteRequestSent);

        return entry.Id;
    }

    private async Task SendAsync(Guid id, int position, DeletionStepState result)
    {
        await Repository.MarkStepSentAsync(id, position, Now);

        await Repository.RecordStepResultAsync(id,
            position,
            result,
            result == DeletionStepState.Failed
                ? DeletionFailureCategory.ServiceUnavailable
                : null,
            Now);
    }

    private static DeletionAuditEntry WithStep(DeletionAuditEntry entry, DeletionAuditStep step) =>
        entry with
        {
            Steps = [.. entry.Steps.Select(existing => existing.Position == step.Position ? step : existing)],
        };

    private async Task<DeletionAuditEntry> SingleAsync() =>
        Assert.Single(await Repository.GetRecentAsync(10));

    private static DeletionAuditEntry SingleRequest() =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Series,
            ManagerId = 7,
            TvdbId = 101,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Now,
            Outcome = DeletionAuditOutcome.Pending,
            DeleteRequestSent = true,
        };

    private static DeletionAuditEntry WriteAhead() =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Season,
            ManagerId = 7,
            TvdbId = 101,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Now,
            Outcome = DeletionAuditOutcome.Pending,
            DeleteRequestSent = false,
            SeasonNumber = 2,
            MonitoringChoice = DeletionMonitoringChoice.UnmonitorSeasonEpisodes,
            Steps =
            [
                new()
                {
                    Position = 0,
                    Kind = DeletionStepKind.UnmonitorEpisodes,
                    EpisodeCount = 12,
                    State = DeletionStepState.Planned,
                    UpdatedUtc = Now,
                },
                new()
                {
                    Position = 1,
                    Kind = DeletionStepKind.DeleteEpisodeFile,
                    EpisodeFileId = 7001,
                    SizeBytes = 1_000_000,
                    State = DeletionStepState.Planned,
                    UpdatedUtc = Now,
                },
                new()
                {
                    Position = 2,
                    Kind = DeletionStepKind.DeleteEpisodeFile,
                    EpisodeFileId = 7002,
                    SizeBytes = 2_000_000,
                    State = DeletionStepState.Planned,
                    UpdatedUtc = Now,
                },
            ],
        };

    private sealed class TestFactory(Func<CleanarrDbContext> create) : IDbContextFactory<CleanarrDbContext>
    {
        public CleanarrDbContext CreateDbContext() =>
            create();

        public Task<CleanarrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(create());
    }
}
