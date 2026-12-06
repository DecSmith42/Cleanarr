using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Television;

namespace Cleanarr.Application.Tests.Television;

/// <summary>
///     <see cref="SeasonBulkDeletion" /> (design 06 PR 6a): target selection from the reloaded season preview, the
///     requests built from each preflight, and the loop with its stop rule (section 11.8). The loop's link between the
///     file-step counts and the audit entry's <c>DeleteRequestSent</c> is pinned through the real auditor in
///     <see cref="SonarrSeasonManagementServiceTests" />.
/// </summary>
public sealed class SeasonBulkDeletionTests
{
    // ---- Selection: the reload refusal ----

    [Fact]
    public void SelectTargets_WhenTheReloadedPreviewIsWithheld_RefusesWithNothingSelected()
    {
        var preview = Preview(available: false, Season(1, 1), Season(2, 1));

        var selection = SeasonBulkDeletion.SelectTargets(preview, volumeMode: false, throughRank: 2);

        Assert.Empty(selection.Targets);
        Assert.Equal(SeasonBulkDeletion.PreviewUnavailableReason, selection.RefusalReason);
    }

    [Fact]
    public void SelectTargets_InVolumeMode_RefusesEvenWhenAPreviewIsAvailable()
    {
        var preview = Preview(available: true, Season(1, 1));

        var selection = SeasonBulkDeletion.SelectTargets(preview, volumeMode: true, throughRank: 1);

        Assert.Empty(selection.Targets);
        Assert.Equal(SeasonBulkDeletion.VolumeModeReason, selection.RefusalReason);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void SelectTargets_WithNoRankSelected_Refuses(int throughRank)
    {
        var selection = SeasonBulkDeletion.SelectTargets(Preview(available: true, Season(1, 1)),
            volumeMode: false,
            throughRank);

        Assert.Empty(selection.Targets);
        Assert.Equal(SeasonBulkDeletion.NoTargetsReason, selection.RefusalReason);
    }

    [Fact]
    public void SelectTargets_WhenThePreviewIsEmpty_Refuses()
    {
        var selection = SeasonBulkDeletion.SelectTargets(Preview(available: true), volumeMode: false, throughRank: 5);

        Assert.Equal(SeasonBulkDeletion.NoTargetsReason, selection.RefusalReason);
    }

    [Fact]
    public void SelectTargets_TakesTheReloadedSeasonsRankedOneThroughTheRank_InRankOrder()
    {
        var preview = Preview(available: true, Season(4, 2), Season(1, 1), Season(4, 1), Season(9, 3));

        var selection = SeasonBulkDeletion.SelectTargets(preview, volumeMode: false, throughRank: 3);

        Assert.Null(selection.RefusalReason);
        Assert.Equal([(4, 2), (1, 1), (4, 1)], selection.Targets.Select(s => (s.SonarrId, s.SeasonNumber)));
    }

    [Fact]
    public void SelectTargets_ARankPastTheEnd_TakesEverySeason()
    {
        var selection = SeasonBulkDeletion.SelectTargets(Preview(available: true, Season(1, 1), Season(2, 1)),
            volumeMode: false,
            throughRank: 10);

        Assert.Equal(2, selection.Targets.Count);
    }

    // ---- Requests from preflights ----

    [Fact]
    public void CreateRequests_UsesEachPreflightsFilesAndSettings_WithTheBulkTriggerAndOneMonitoringChoice()
    {
        var first = Preflight(1, 2, [11, 12], recycleBin: true, autoUnmonitor: false);
        var second = Preflight(3, 1, [31], recycleBin: true, autoUnmonitor: false);

        var requests = SeasonBulkDeletion.CreateRequests([first, second], DeletionMonitoringChoice.LeaveUnchanged);

        Assert.Collection(requests,
            request =>
            {
                Assert.Equal(1, request.SonarrId);
                Assert.Equal(2, request.SeasonNumber);
                Assert.Equal(1_001, request.SeriesTvdbId);
                Assert.Equal(2_001, request.SeriesTmdbId);
                Assert.Equal([11, 12], request.ConfirmedFileIds);
                Assert.True(request.ExpectedRecycleBinConfigured);
                Assert.False(request.ExpectedSonarrAutoUnmonitor);
                Assert.Equal(DeletionTrigger.Bulk, request.Trigger);
                Assert.Equal(DeletionMonitoringChoice.LeaveUnchanged, request.Monitoring);
            },
            request =>
            {
                Assert.Equal(3, request.SonarrId);
                Assert.Equal([31], request.ConfirmedFileIds);
                Assert.Equal(DeletionTrigger.Bulk, request.Trigger);
            });
    }

    [Fact]
    public void CreateRequests_RejectsAnUnknownMonitoringChoice() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SeasonBulkDeletion.CreateRequests([Preflight(1, 1, [1])], (DeletionMonitoringChoice)99));

    // ---- Preflight identity ----

    [Fact]
    public void PreflightsMatchTargets_WhenEachPreflightReadItsTarget_AndRequestsCarryThatIdentity()
    {
        var targets = new[] { Season(1, 2), Season(3, 1) };
        var preflights = new[] { Preflight(1, 2, [11]), Preflight(3, 1, [31]) };

        Assert.True(SeasonBulkDeletion.PreflightsMatchTargets(targets, preflights));

        var requests = SeasonBulkDeletion.CreateRequests(preflights, DeletionMonitoringChoice.LeaveUnchanged);

        Assert.Equal(targets.Select(target => target.SeriesTvdbId),
            requests.Select(request => (int?)request.SeriesTvdbId));
    }

    [Fact]
    public void PreflightsMatchTargets_RefusesWhenASeriesTvdbIdChangedSinceTheOverview()
    {
        // A TV run completed while the deletion was prepared, and Sonarr ID 3 now carries another series.
        var targets = new[] { Season(1, 2), Season(3, 1) };
        var preflights = new[] { Preflight(1, 2, [11]), Preflight(3, 1, [31]) with { SeriesTvdbId = 9_999 } };

        Assert.False(SeasonBulkDeletion.PreflightsMatchTargets(targets, preflights));
    }

    [Fact]
    public void PreflightsMatchTargets_RefusesATargetWithNoSeriesTvdbId() =>
        Assert.False(SeasonBulkDeletion.PreflightsMatchTargets([Season(1, 2) with { SeriesTvdbId = null }],
            [Preflight(1, 2, [11])]));

    [Fact]
    public void PreflightsMatchTargets_RefusesAnotherSeasonSonarrIdOrCount()
    {
        Assert.False(SeasonBulkDeletion.PreflightsMatchTargets([Season(1, 2)], [Preflight(1, 3, [11])]));
        Assert.False(SeasonBulkDeletion.PreflightsMatchTargets([Season(1, 2)],
            [Preflight(2, 2, [11]) with { SeriesTvdbId = 1_001 }]));
        Assert.False(SeasonBulkDeletion.PreflightsMatchTargets([Season(1, 2), Season(3, 1)], [Preflight(1, 2, [11])]));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void SettingsAgree_OnlyWhenEveryPreflightReadTheSameSettings(
        bool secondRecycleBin,
        bool secondAutoUnmonitor,
        bool expected)
    {
        var preflights = new[]
        {
            Preflight(1, 1, [1], recycleBin: true, autoUnmonitor: false),
            Preflight(2, 1, [2], recycleBin: secondRecycleBin, autoUnmonitor: secondAutoUnmonitor),
        };

        Assert.Equal(expected, SeasonBulkDeletion.SettingsAgree(preflights));
    }

    // ---- The stop rule (section 11.8) ----

    public static TheoryData<DeletionAuditOutcome, bool, SeasonFileStepCounts, bool> StopCases =>
        new()
        {
            { DeletionAuditOutcome.Deleted, true, new(2, 2, 0, 0, 0), false },
            { DeletionAuditOutcome.Refused, true, new(2, 0, 0, 0, 2), false },
            // Failed with only the unmonitor step sent: no file DELETE, so the loop goes on.
            { DeletionAuditOutcome.Failed, true, new(2, 0, 0, 0, 2), false },
            { DeletionAuditOutcome.Failed, true, new(2, 0, 0, 1, 1), true },
            { DeletionAuditOutcome.Failed, true, new(1, 0, 1, 0, 0), true },
            { DeletionAuditOutcome.Incomplete, true, new(2, 1, 0, 1, 0), true },
            { DeletionAuditOutcome.Pending, true, new(2, 0, 0, 0, 2), true },
            // The outcome could not be recorded, so the entry stays Pending.
            { DeletionAuditOutcome.Deleted, false, new(2, 2, 0, 0, 0), true },
            { DeletionAuditOutcome.Refused, false, new(2, 0, 0, 0, 2), true },
        };

    [Theory]
    [MemberData(nameof(StopCases))]
    public void StopsBulk_FollowsTheStopRule(
        DeletionAuditOutcome outcome,
        bool recorded,
        SeasonFileStepCounts files,
        bool expected) =>
        Assert.Equal(expected, SeasonBulkDeletion.StopsBulk(Result(outcome, files, recorded)));

    // ---- The loop ----

    [Fact]
    public async Task RunAsync_StopsAtTheFirstIncompleteAttempt_AndSendsNothingForLaterSeasons()
    {
        var service = new FakeSeasonService();
        service.Results[(1, 1)] = Result(DeletionAuditOutcome.Deleted, new(1, 1, 0, 0, 0));
        service.Results[(2, 1)] = Result(DeletionAuditOutcome.Incomplete, new(2, 1, 0, 1, 0));
        service.Results[(3, 1)] = Result(DeletionAuditOutcome.Deleted, new(1, 1, 0, 0, 0));

        var results = await SeasonBulkDeletion.RunAsync(service,
            [Request(1, 1), Request(2, 1), Request(3, 1), Request(4, 1)],
            CancellationToken.None);

        Assert.Equal([(1, 1), (2, 1)], service.Calls);
        Assert.Equal([
                SeasonBulkItemStatus.Completed,
                SeasonBulkItemStatus.Stopped,
                SeasonBulkItemStatus.NotAttempted,
                SeasonBulkItemStatus.NotAttempted,
            ],
            results.Select(result => result.Status));
        Assert.Null(results[2].Result);
    }

    [Fact]
    public async Task RunAsync_StopsAtAFailedAttemptThatSentAFileDelete()
    {
        var service = new FakeSeasonService();
        service.Results[(1, 1)] = Result(DeletionAuditOutcome.Failed, new(1, 0, 0, 1, 0));

        var results = await SeasonBulkDeletion.RunAsync(service, [Request(1, 1), Request(2, 1)], CancellationToken.None);

        Assert.Equal([(1, 1)], service.Calls);
        Assert.Equal(SeasonBulkItemStatus.NotAttempted, results[1].Status);
    }

    [Fact]
    public async Task RunAsync_StopsWhenAnOutcomeCouldNotBeRecorded()
    {
        var service = new FakeSeasonService();
        service.Results[(1, 1)] = Result(DeletionAuditOutcome.Pending, new(1, 0, 1, 0, 0), recorded: false);

        await SeasonBulkDeletion.RunAsync(service, [Request(1, 1), Request(2, 1)], CancellationToken.None);

        Assert.Equal([(1, 1)], service.Calls);
    }

    [Fact]
    public async Task RunAsync_ARefusalBusyTargetOrChangedIdentity_DoesNotStopTheLoop()
    {
        var service = new FakeSeasonService();
        service.Errors[(1, 1)] = new DeletionRefusedException(["season-files-changed"]);
        service.Errors[(2, 1)] = new DeletionTargetBusyException();
        service.Errors[(3, 1)] = new DeletionIdentityChangedException("changed");
        service.Results[(4, 1)] = Result(DeletionAuditOutcome.Refused, new(1, 0, 0, 0, 1));
        service.Results[(5, 1)] = Result(DeletionAuditOutcome.Failed, new(1, 0, 0, 0, 1));
        service.Results[(6, 1)] = Result(DeletionAuditOutcome.Deleted, new(1, 1, 0, 0, 0));

        var results = await SeasonBulkDeletion.RunAsync(service,
            [Request(1, 1), Request(2, 1), Request(3, 1), Request(4, 1), Request(5, 1), Request(6, 1)],
            CancellationToken.None);

        Assert.Equal(6, service.Calls.Count);
        Assert.Equal([
                SeasonBulkItemStatus.Thrown,
                SeasonBulkItemStatus.Thrown,
                SeasonBulkItemStatus.Thrown,
                SeasonBulkItemStatus.Completed,
                SeasonBulkItemStatus.Completed,
                SeasonBulkItemStatus.Completed,
            ],
            results.Select(result => result.Status));
        Assert.IsType<DeletionTargetBusyException>(results[1].Error);
    }

    [Fact]
    public async Task RunAsync_SendsEachAttemptWithoutTheStopToken_AndChecksItOnlyBetweenAttempts()
    {
        using var stop = new CancellationTokenSource();
        var service = new FakeSeasonService
        {
            OnCall = (_, token) =>
            {
                Assert.Equal(CancellationToken.None, token);
                stop.Cancel();
            },
        };

        var results = await SeasonBulkDeletion.RunAsync(service, [Request(1, 1), Request(2, 1)], stop.Token);

        Assert.Equal([(1, 1)], service.Calls);
        Assert.Equal(SeasonBulkItemStatus.Completed, results[0].Status);
        Assert.Equal(SeasonBulkItemStatus.NotAttempted, results[1].Status);
    }

    [Fact]
    public async Task RunAsync_ReportsProgressBeforeEachAttempt_AndAThrowingCallbackStopsNothing()
    {
        var service = new FakeSeasonService();
        var seen = new List<int>();

        var results = await SeasonBulkDeletion.RunAsync(service,
            [Request(1, 1), Request(2, 1)],
            CancellationToken.None,
            index =>
            {
                seen.Add(index);

                throw new InvalidOperationException("Progress failed.");
            });

        Assert.Equal([0, 1], seen);
        Assert.Equal([(1, 1), (2, 1)], service.Calls);
        Assert.All(results, result => Assert.Equal(SeasonBulkItemStatus.Completed, result.Status));
    }

    [Fact]
    public async Task RunAsync_RefusesARequestWithoutTheBulkTrigger_BeforeSendingAnything()
    {
        var service = new FakeSeasonService();
        var single = Request(2, 1) with { Trigger = DeletionTrigger.SingleRow };

        await Assert.ThrowsAsync<ArgumentException>(() =>
            SeasonBulkDeletion.RunAsync(service, [Request(1, 1), single], CancellationToken.None));

        Assert.Empty(service.Calls);
    }

    // ---- Helpers ----

    private static TvSeasonStorageRecommendation Preview(bool available, params TvSeasonRankingItem[] items) =>
        new()
        {
            IsAvailable = available,
            UnavailableReason = available
                ? null
                : "Withheld.",
            Items = items,
        };

    private static TvSeasonRankingItem Season(int sonarrId, int seasonNumber) =>
        new()
        {
            SonarrId = sonarrId,
            SeriesTvdbId = sonarrId + 1_000,
            SeasonNumber = seasonNumber,
        };

    private static SeasonDeletionPreflight Preflight(
        int sonarrId,
        int seasonNumber,
        int[] fileIds,
        bool recycleBin = true,
        bool autoUnmonitor = false) =>
        new()
        {
            SonarrId = sonarrId,
            SeriesTvdbId = sonarrId + 1_000,
            SeriesTmdbId = sonarrId + 2_000,
            SeasonNumber = seasonNumber,
            SeriesTitle = "Series",
            CurrentFileCount = fileIds.Length,
            CurrentFileIds = fileIds,
            CurrentBytes = fileIds.Length * 100L,
            RankedFileCount = fileIds.Length,
            RankedBytes = fileIds.Length * 100L,
            RecycleBinConfigured = recycleBin,
            SonarrAutoUnmonitor = autoUnmonitor,
        };

    private static SeasonDeletionRequest Request(int sonarrId, int seasonNumber) =>
        new(sonarrId,
            sonarrId + 1_000,
            null,
            seasonNumber,
            DeletionTrigger.Bulk,
            DeletionMonitoringChoice.LeaveUnchanged,
            true,
            false,
            [sonarrId * 10]);

    private static SeasonDeletionResult Result(
        DeletionAuditOutcome outcome,
        SeasonFileStepCounts files,
        bool recorded = true) =>
        new()
        {
            AuditId = Guid.NewGuid(),
            Outcome = outcome,
            OutcomeRecorded = recorded,
            Files = files,
        };

    private sealed class FakeSeasonService : ISonarrSeasonManagementService
    {
        public Dictionary<(int SonarrId, int Season), SeasonDeletionResult> Results { get; } = [];

        public Dictionary<(int SonarrId, int Season), Exception> Errors { get; } = [];

        public List<(int SonarrId, int Season)> Calls { get; } = [];

        public Action<SeasonDeletionRequest, CancellationToken>? OnCall { get; init; }

        public Task<SeasonDeletionPreflight> GetDeletionPreflightAsync(
            int sonarrId,
            int seasonNumber,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SeasonDeletionResult> DeleteSeasonAsync(
            SeasonDeletionRequest request,
            CancellationToken cancellationToken = default)
        {
            var key = (request.SonarrId, request.SeasonNumber);
            Calls.Add(key);
            OnCall?.Invoke(request, cancellationToken);

            if (Errors.TryGetValue(key, out var error))
                return Task.FromException<SeasonDeletionResult>(error);

            return Task.FromResult(Results.GetValueOrDefault(key) ??
                                   Result(DeletionAuditOutcome.Deleted, new(1, 1, 0, 0, 0)));
        }

        public Task<IReadOnlyDictionary<SeasonAttemptKey, SeasonDeletionAttemptSummary>> GetLatestAttemptsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
