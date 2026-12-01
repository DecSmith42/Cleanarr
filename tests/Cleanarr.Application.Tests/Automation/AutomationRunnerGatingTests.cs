using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Storage;
using Cleanarr.Domain.Automation;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Automation;

/// <summary>Every gate and skip of design 08 section 8.2 steps 1 to 9 that applies to a dry-run.</summary>
public sealed class AutomationRunnerGatingTests
{
    [Fact]
    public async Task MeasurementsTakenAfterTheRunStarted_AreNotFutureDated()
    {
        // A real provider stamps its reading when it measures, after the run took its start time.
        var harness = new RunnerHarness();

        harness.Movies.MeasureFactory = () =>
        {
            harness.Clock.UtcNow = harness.Clock.UtcNow.AddMilliseconds(5);

            return Measurement(asOfUtc: harness.Clock.UtcNow);
        };

        harness.Movies.PreviewFactory = () =>
        {
            harness.Clock.UtcNow = harness.Clock.UtcNow.AddMilliseconds(5);

            return Preview() with
            {
                AsOfUtc = harness.Clock.UtcNow,
            };
        };

        var outcome = await harness.RunAsync();

        Assert.NotEqual(AutomationRunStatus.Skipped, outcome.Status);
        Assert.Null(outcome.SkipReason);
    }

    [Fact]
    public async Task MeasurementAfterTheValidationTime_IsStillFutureDated()
    {
        var harness = new RunnerHarness();
        harness.Movies.Measurement = Measurement(asOfUtc: Now.AddMinutes(5));

        var outcome = await harness.RunAsync();

        AssertSkipped(harness, outcome, AutomationSkipReason.MeasurementUnavailable);
    }

    [Fact]
    public async Task ScheduledRunUnderOff_RecordsNothing()
    {
        var harness = new RunnerHarness();
        harness.Movies.Policy = Off(harness.Movies.Policy);

        var outcome = await harness.RunAsync(AutomationRunTrigger.Scheduled);

        Assert.Equal(AutomationRunOutcome.NotRecorded(AutomationSkipReason.ModeOff), outcome);
        Assert.Empty(harness.Runs.Runs);
        Assert.Equal(0, harness.Control.Reads);
        Assert.Equal(0, harness.Movies.MeasureCalls);
    }

    [Fact]
    public async Task ManualDryRunUnderOff_RunsWithTheCurrentLimitsAndTarget()
    {
        var harness = new RunnerHarness();
        harness.Movies.Policy = AutomationRunnerTests.WithLimits(Off(harness.Movies.Policy), maxItems: 2);

        var outcome = await harness.RunAsync();

        var (run, items) = harness.Single();
        Assert.Equal(AutomationRunStatus.Stopped, outcome.Status);
        Assert.Equal(AutomationMode.DryRun, run.Mode);
        Assert.Equal(AutomationRunTrigger.ManualDryRun, run.Trigger);
        Assert.Equal(2, run.MaxItemsPerRun);
        Assert.Equal(60 * GiB, run.TargetFreeBytes);
        Assert.Equal(2, items.Count);
        Assert.All(items, item => Assert.Equal(AutomationItemOutcome.WouldDelete, item.Outcome));
    }

    [Theory]
    [InlineData(AutomationRunTrigger.Scheduled)]
    [InlineData(AutomationRunTrigger.ManualDryRun)]
    public async Task ExecutePolicy_StillRunsAsADryRun(AutomationRunTrigger trigger)
    {
        var harness = new RunnerHarness();

        harness.Movies.Policy = harness.Movies.Policy with
        {
            Mode = AutomationMode.Execute,
        };

        await harness.RunAsync(trigger);

        var (run, items) = harness.Single();
        Assert.Equal(AutomationMode.DryRun, run.Mode);
        Assert.Equal(trigger, run.Trigger);
        Assert.All(items, item => Assert.Equal(AutomationItemOutcome.WouldDelete, item.Outcome));
        Assert.Empty(harness.Audits.Entries);
    }

    [Theory]
    [InlineData(AutomationRunTrigger.Scheduled)]
    [InlineData(AutomationRunTrigger.ManualDryRun)]
    public async Task VolumeMode_SkipsBeforeAnyMeasurement(AutomationRunTrigger trigger)
    {
        var harness = new RunnerHarness
        {
            VolumeMode = true,
        };

        var outcome = await harness.RunAsync(trigger);

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.VolumeModeConfigured);
        Assert.Equal(AutomationText.VolumeModeReason, run.SkipDetail);
        Assert.Equal(0, harness.Movies.MeasureCalls);
        Assert.Empty(harness.Movies.PreviewRunIds);
        Assert.Equal(0, harness.Control.Reads);
    }

    [Fact]
    public async Task KillSwitchPaused_Skips()
    {
        var harness = new RunnerHarness();
        await harness.Control.SetPausedAsync(true, Now.AddHours(-1));

        var outcome = await harness.RunAsync();

        AssertSkipped(harness, outcome, AutomationSkipReason.KillSwitch);
        Assert.Equal(0, harness.Movies.MeasureCalls);
    }

    [Theory]
    [InlineData(-60)]
    [InlineData(-23 * 60)]
    [InlineData(60)]
    public async Task ScheduledRunInsideTheCoolDown_RecordsNothing(int lastStartMinutesFromNow)
    {
        var harness = new RunnerHarness();
        var seeded = harness.Runs.Seed(FinishedRun(Now.AddMinutes(lastStartMinutesFromNow)));

        var outcome = await harness.RunAsync(AutomationRunTrigger.Scheduled);

        Assert.Equal(AutomationRunOutcome.NotRecorded(AutomationSkipReason.CoolDown), outcome);
        Assert.Equal([seeded], harness.Runs.Runs);
        Assert.Equal(0, harness.Movies.MeasureCalls);
    }

    [Fact]
    public async Task ScheduledRunAfterTheCoolDown_Runs()
    {
        var harness = new RunnerHarness();
        harness.Runs.Seed(FinishedRun(Now.AddHours(-24)));

        var outcome = await harness.RunAsync(AutomationRunTrigger.Scheduled);

        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
    }

    [Fact]
    public async Task ManualDryRun_HasNoCoolDown()
    {
        var harness = new RunnerHarness();
        harness.Runs.Seed(FinishedRun(Now.AddMinutes(-1)));

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
    }

    /// <summary>
    ///     Current behavior: the cool-down is per library and effective mode, and a manual dry-run is a DryRun run, so
    ///     it delays the next scheduled dry-run. It never delays an execute run (design 08 section 9.3).
    /// </summary>
    [Fact]
    public async Task ManualDryRun_CountsTowardTheNextScheduledDryRunCoolDown()
    {
        var harness = new RunnerHarness();
        await harness.RunAsync();

        harness.Clock.UtcNow = Now.AddHours(1);
        harness.Movies.UseRun(CleanRun(Now.AddMinutes(45)));

        var outcome = await harness.RunAsync(AutomationRunTrigger.Scheduled, Now.AddMinutes(30));

        Assert.Equal(AutomationRunOutcome.NotRecorded(AutomationSkipReason.CoolDown), outcome);
        Assert.Single(harness.Runs.Runs);
    }

    [Fact]
    public async Task CoolDownIsPerLibrary()
    {
        var harness = new RunnerHarness();
        harness.Runs.Seed(FinishedRun(Now.AddMinutes(-1)));

        var outcome = await harness.RunAsync(AutomationRunTrigger.Scheduled, library: AutomationLibrary.Television);

        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
    }

    [Theory]
    [InlineData("started-before-cycle")]
    [InlineData("running")]
    [InlineData("failed")]
    [InlineData("blocking-storage")]
    [InlineData("blocking-default")]
    [InlineData("blocking-and-informational")]
    public async Task ScheduledRunWithoutACleanRankingFromThisCycle_SkipsRankingNotClean(string scenario)
    {
        var harness = new RunnerHarness();
        var clean = CleanRun();

        harness.Movies.LatestRun = scenario switch
        {
            "started-before-cycle" => CleanRun(Now.AddHours(-2)),
            "running" => clean with
            {
                Status = RankingRunStatus.Running,
                CompletedUtc = null,
            },
            "failed" => clean with
            {
                Status = RankingRunStatus.Failed,
            },
            "blocking-storage" => clean with
            {
                Failures = [Failure("Storage")],
            },
            "blocking-default" => clean with
            {
                Failures =
                [
                    new()
                    {
                        Source = "Tmdb",
                        ErrorMessage = "Synthetic failure.",
                        OccurredUtc = Now,
                    },
                ],
            },
            "blocking-and-informational" => clean with
            {
                Failures = [Failure("Seerr", SourceFailureSeverity.Informational), Failure("Tautulli")],
            },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        // A clean completed run exists, but a scheduled run reads only the latest run of this cycle.
        harness.Movies.LatestCompletedRun = CleanRun(Now.AddMinutes(-50));

        var outcome = await harness.RunAsync(AutomationRunTrigger.Scheduled, Now.AddHours(-1));

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.RankingNotClean);
        Assert.Null(run.RankingRunId);
        Assert.Equal(3, run.RankingPolicyVersion);
        Assert.Equal(0, harness.Movies.MeasureCalls);
    }

    [Fact]
    public async Task ScheduledRunWithOnlyInformationalFailures_GoesAhead()
    {
        var harness = new RunnerHarness();

        harness.Movies.UseRun(CleanRun() with
        {
            Failures =
            [
                Failure("Seerr", SourceFailureSeverity.Informational),
                Failure("StorageAllocation", SourceFailureSeverity.Informational),
            ],
        });

        var outcome = await harness.RunAsync(AutomationRunTrigger.Scheduled);

        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
    }

    [Fact]
    public async Task ScheduledRunStartedExactlyAtTheCycleStart_GoesAhead()
    {
        var harness = new RunnerHarness();
        var run = harness.Movies.UseRun(CleanRun(Now.AddHours(-1)));

        var outcome = await harness.RunAsync(AutomationRunTrigger.Scheduled, run.StartedUtc);

        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("blocking")]
    [InlineData("stale")]
    [InlineData("future-dated")]
    public async Task ManualDryRunWithoutACleanFreshCompletedRanking_SkipsRankingNotClean(string scenario)
    {
        var harness = new RunnerHarness();
        var clean = CleanRun();

        harness.Movies.LatestCompletedRun = scenario switch
        {
            "none" => null,
            "blocking" => clean with
            {
                Failures = [Failure("Storage")],
            },
            "stale" => clean with
            {
                StartedUtc = Now.AddDays(-8),
                CompletedUtc = Now.AddDays(-7).AddMinutes(-1),
            },
            "future-dated" => clean with
            {
                CompletedUtc = Now.AddMinutes(1),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        var outcome = await harness.RunAsync();

        AssertSkipped(harness, outcome, AutomationSkipReason.RankingNotClean);
        Assert.Equal(0, harness.Movies.MeasureCalls);
    }

    [Fact]
    public async Task ManualDryRun_UsesTheLatestCompletedRankingEvenWhenANewerRunFailed()
    {
        var harness = new RunnerHarness();
        var completed = harness.Movies.LatestCompletedRun!;

        harness.Movies.LatestRun = CleanRun(Now.AddMinutes(-5)) with
        {
            Status = RankingRunStatus.Failed,
        };

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
        Assert.Equal(completed.RunId, harness.Single().Run.RankingRunId);
    }

    [Fact]
    public async Task ManualDryRun_CompletedExactlyAtTheFreshnessThreshold_GoesAhead()
    {
        var harness = new RunnerHarness();

        harness.Movies.UseRun(CleanRun() with
        {
            StartedUtc = Now.AddDays(-7).AddMinutes(-10),
            CompletedUtc = Now.AddDays(-7),
        });

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
    }

    [Fact]
    public async Task RankingPolicyNotApproved_IsAWarningOnADryRunNotASkip()
    {
        var harness = new RunnerHarness();

        harness.Movies.RankingPolicy = harness.Movies.RankingPolicy with
        {
            Version = 4,
        };

        var outcome = await harness.RunAsync();

        var run = harness.Single().Run;
        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
        Assert.Null(outcome.SkipReason);
        Assert.Equal(AutomationRunWarnings.RankingPolicyNotApproved, run.Warnings);
        Assert.Equal(4, run.RankingPolicyVersion);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("throws")]
    [InlineData("future-dated")]
    [InlineData("stale")]
    [InlineData("free-above-total")]
    public async Task InvalidRunMeasurement_SkipsMeasurementUnavailable(string scenario)
    {
        var harness = new RunnerHarness();

        switch (scenario)
        {
            case "null":
                harness.Movies.Measurement = null;

                break;
            case "throws":
                harness.Movies.MeasureFailure = new IOException("Synthetic measurement failure.");

                break;
            case "future-dated":
                harness.Movies.Measurement = Measurement(asOfUtc: Now.AddSeconds(1));

                break;
            case "stale":
                harness.Movies.Measurement = Measurement(asOfUtc: Now.AddHours(-1).AddSeconds(-1));

                break;
            case "free-above-total":
                harness.Movies.Measurement = new StorageMeasurement
                {
                    FreeBytes = 1_001 * GiB,
                    TotalBytes = 1_000 * GiB,
                    AsOfUtc = Now.AddMinutes(-1),
                };

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.MeasurementUnavailable);
        Assert.Null(run.SkipDetail);
        Assert.Null(run.StartFreeBytes);
        Assert.Equal(harness.Movies.LatestCompletedRun!.RunId, run.RankingRunId);
        Assert.Equal(1, harness.Movies.MeasureCalls);
        Assert.Empty(harness.Movies.PreviewRunIds);
    }

    [Fact]
    public async Task TargetNotSet_Skips()
    {
        var harness = new RunnerHarness();

        harness.Movies.Policy = Off(harness.Movies.Policy) with
        {
            TargetFreeBytes = null,
        };

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.TargetNotSet);
        Assert.Equal(50 * GiB, run.StartFreeBytes);
        Assert.Empty(harness.Movies.PreviewRunIds);
    }

    [Fact]
    public async Task TargetAboveTheCurrentRankingBuffer_Skips()
    {
        var harness = new RunnerHarness();

        harness.Movies.RankingPolicy = harness.Movies.RankingPolicy with
        {
            FreeSpaceBufferBytes = 60 * GiB - 1,
        };

        var outcome = await harness.RunAsync();

        AssertSkipped(harness, outcome, AutomationSkipReason.TargetAboveBuffer);
        Assert.Empty(harness.Movies.PreviewRunIds);
    }

    [Fact]
    public async Task TargetAlreadyMetByTheMeasurement_Skips()
    {
        var harness = new RunnerHarness();
        harness.Movies.Measurement = Measurement(60 * GiB);

        var outcome = await harness.RunAsync();

        AssertSkipped(harness, outcome, AutomationSkipReason.TargetAlreadyMet);
        Assert.Empty(harness.Movies.PreviewRunIds);
    }

    [Fact]
    public async Task ByteLimitNotSet_Skips()
    {
        var harness = new RunnerHarness();

        harness.Movies.Policy = Off(harness.Movies.Policy) with
        {
            Limits = harness.Movies.Policy.Limits with
            {
                MaxBytesPerRun = null,
            },
        };

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.ByteLimitNotSet);
        Assert.Null(run.MaxBytesPerRun);
        Assert.Empty(harness.Movies.PreviewRunIds);
    }

    [Fact]
    public async Task WithheldPreview_SkipsWithTheWorkflowReasonAsDetail()
    {
        var harness = new RunnerHarness();

        harness.Movies.Preview = new()
        {
            WithheldReason = "The movie storage measurement is stale.",
        };

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.RecommendationsWithheld);
        Assert.Equal("The movie storage measurement is stale.", run.SkipDetail);
    }

    [Fact]
    public async Task PreviewFromAnotherRun_SkipsWithTheRankingChangedDetail()
    {
        var harness = new RunnerHarness();

        harness.Movies.Preview = new()
        {
            RunMismatch = true,
        };

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.RecommendationsWithheld);
        Assert.Equal(AutomationText.RankingChangedBeforeStartDetail, run.SkipDetail);
    }

    [Theory]
    [InlineData("free-missing")]
    [InlineData("total-missing")]
    [InlineData("as-of-missing")]
    [InlineData("stale")]
    [InlineData("future-dated")]
    [InlineData("free-above-total")]
    public async Task InvalidPreviewMeasurement_SkipsMeasurementUnavailable(string scenario)
    {
        var harness = new RunnerHarness();
        var preview = Preview();

        harness.Movies.Preview = scenario switch
        {
            "free-missing" => preview with
            {
                FreeBytes = null,
            },
            "total-missing" => preview with
            {
                TotalBytes = null,
            },
            "as-of-missing" => preview with
            {
                AsOfUtc = null,
            },
            "stale" => preview with
            {
                AsOfUtc = Now.AddHours(-1).AddSeconds(-1),
            },
            "future-dated" => preview with
            {
                AsOfUtc = Now.AddSeconds(1),
            },
            "free-above-total" => preview with
            {
                TotalBytes = 50 * GiB - 1,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.MeasurementUnavailable);
        Assert.Equal(AutomationText.PreviewMeasurementInvalidDetail, run.SkipDetail);
        Assert.Empty(harness.Movies.Revalidations);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task PreviewAndRunMeasurementsMoreThanOneGiBApart_Skip(int direction)
    {
        var harness = new RunnerHarness();

        harness.Movies.Preview = Preview() with
        {
            FreeBytes = 50 * GiB + direction * (GiB + 1),
        };

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.MeasurementUnavailable);
        Assert.Equal(AutomationText.MeasurementsDisagreeDetail, run.SkipDetail);
    }

    [Theory]
    [InlineData(50 * GiB + GiB / 2, 50 * GiB)]
    [InlineData(50 * GiB, 50 * GiB + GiB / 2)]
    [InlineData(50 * GiB, 51 * GiB)]
    public async Task MeasurementsWithinTheTolerance_PlanFromTheHigherFreeValue(long runFree, long previewFree)
    {
        var harness = new RunnerHarness();
        harness.Movies.Measurement = Measurement(runFree);

        harness.Movies.Preview = Preview() with
        {
            FreeBytes = previewFree,
        };

        await harness.RunAsync();

        var higher = Math.Max(runFree, previewFree);
        var (run, items) = harness.Single();
        Assert.Equal(higher, run.StartFreeBytes);
        Assert.Equal(higher + 4 * GiB, items[0].ProjectedFreeBytesAfter);
    }

    [Fact]
    public async Task HigherMeasurementMeetingTheTarget_SkipsTargetAlreadyMet()
    {
        var harness = new RunnerHarness();
        harness.Movies.Measurement = Measurement(59 * GiB + GiB / 2);

        harness.Movies.Preview = Preview() with
        {
            FreeBytes = 60 * GiB,
        };

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.TargetAlreadyMet);
        Assert.Equal(60 * GiB, run.StartFreeBytes);
    }

    [Fact]
    public async Task PreviouslyDeletedIdentity_IsExcludedAndRecordedOnceTheRunStarts()
    {
        var harness = new RunnerHarness();
        await harness.Audits.AddAsync(Audit(DeletionMediaKind.Movie, 602, DeletionAuditOutcome.Deleted));

        // The same TMDb ID under another media kind is another namespace.
        await harness.Audits.AddAsync(Audit(DeletionMediaKind.Series, 603, DeletionAuditOutcome.Deleted));

        await harness.RunAsync();

        var (run, items) = harness.Single();
        Assert.Equal(2, run.ItemsPlanned);
        Assert.Equal([1, 3], harness.Movies.Revalidations.Select(entry => entry.Item.ManagerId));

        Assert.Equal([(0, 1, AutomationItemOutcome.WouldDelete), (1, 3, AutomationItemOutcome.WouldDelete),
                (2, 2, AutomationItemOutcome.ExcludedAntiChurn)],
            items.Select(item => (item.Position, item.ManagerId, item.Outcome)));

        Assert.Equal(0, items[2].CumulativeExpectedBytes);
        Assert.Null(items[2].ProjectedFreeBytesAfter);
        Assert.Equal(AutomationStopReason.PlanExhausted, run.StopReason);
    }

    [Fact]
    public async Task ConfirmedDeletedReview_AlsoExcludesTheIdentity()
    {
        var harness = new RunnerHarness();
        var attempt = Audit(DeletionMediaKind.Movie, 601, DeletionAuditOutcome.Failed) with
        {
            DeleteRequestSent = true,
        };

        await harness.Audits.AddAsync(attempt);
        await harness.Audits.AddReviewAsync(new(attempt.Id, DeletionAuditResolution.ConfirmedDeleted, Now));

        await harness.RunAsync();

        Assert.Equal([2, 3], harness.Movies.Revalidations.Select(entry => entry.Item.ManagerId));
    }

    [Fact]
    public async Task EveryCandidateExcludedByAntiChurn_SkipsNoCandidates()
    {
        var harness = new RunnerHarness();

        foreach (var tmdbId in new[] { 601, 602, 603 })
            await harness.Audits.AddAsync(Audit(DeletionMediaKind.Movie, tmdbId, DeletionAuditOutcome.Deleted));

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.NoCandidates);
        Assert.Equal(AutomationText.AllAntiChurnDetail, run.SkipDetail);
        Assert.Empty(harness.Runs.Items(run.Id));
        Assert.Empty(harness.Movies.Revalidations);
    }

    [Fact]
    public async Task FirstItemWithAnIncompleteKey_SkipsNoCandidates()
    {
        var harness = new RunnerHarness();

        harness.Movies.Preview = Preview(new(new MoviePlanKey(0, 601), 0, 601, null, "Synthetic", 4 * GiB, 10),
            Movie(2));

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.NoCandidates);
        Assert.Equal(AutomationText.FirstItemIncompleteDetail, run.SkipDetail);
    }

    [Fact]
    public async Task FirstItemOverTheByteLimit_SkipsNoCandidates()
    {
        var harness = new RunnerHarness();
        harness.Movies.Policy = AutomationRunnerTests.WithLimits(harness.Movies.Policy, maxBytes: 4 * GiB - 1);

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.NoCandidates);
        Assert.Equal(AutomationText.FirstItemOverByteLimitDetail, run.SkipDetail);
    }

    [Fact]
    public async Task EmptyPreview_SkipsNoCandidates()
    {
        var harness = new RunnerHarness();

        harness.Movies.Preview = Preview() with
        {
            Items = [],
        };

        var outcome = await harness.RunAsync();

        var run = AssertSkipped(harness, outcome, AutomationSkipReason.NoCandidates);
        Assert.Equal(AutomationText.NoRecommendationsDetail, run.SkipDetail);
    }

    private static AutomationRunRecord AssertSkipped(
        RunnerHarness harness,
        AutomationRunOutcome outcome,
        AutomationSkipReason reason)
    {
        var (run, items) = harness.Single();
        Assert.Equal(new(run.Id, AutomationRunStatus.Skipped, null, reason), outcome);
        Assert.Equal(AutomationRunStatus.Skipped, run.Status);
        Assert.Equal(reason, run.SkipReason);
        Assert.Equal(AutomationMode.DryRun, run.Mode);
        Assert.Equal(0, run.ItemsPlanned);
        Assert.Empty(items);
        Assert.Empty(harness.Movies.Revalidations);
        Assert.Null(harness.RunControl.ActiveLibrary);

        return run;
    }

    private static AutomationPolicySettings Off(AutomationPolicySettings policy) =>
        policy with
        {
            Mode = AutomationMode.Off,
        };

    private static AutomationRunRecord FinishedRun(DateTimeOffset startedUtc) =>
        new()
        {
            Id = Guid.NewGuid(),
            Library = AutomationLibrary.Movies,
            Mode = AutomationMode.DryRun,
            Trigger = AutomationRunTrigger.Scheduled,
            Status = AutomationRunStatus.Completed,
            AutomationPolicyVersion = 1,
            MaxItemsPerRun = 5,
            StartedUtc = startedUtc,
        };

    private static DeletionAuditEntry Audit(DeletionMediaKind kind, int tmdbId, DeletionAuditOutcome outcome) =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = kind,
            ManagerId = tmdbId - 600,
            TmdbId = tmdbId,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Now.AddDays(-30),
            Outcome = outcome,
        };
}
