using Cleanarr.Seerr;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Deletion;
using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Television;
using Cleanarr.Domain.Time;
using Cleanarr.Sonarr;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Television;

public sealed class SonarrSeriesManagementServiceTests
{
    private static DateTimeOffset Now => TvTestData.Now;

    [Fact]
    public async Task DeleteSeriesAsync_WhenStillEligibleAndUnprotected_Deletes()
    {
        var harness = new Harness();

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_AutomatedTrigger_ThrowsBeforeAnySourceCallOrAuditEntry()
    {
        var harness = new Harness();

        await Assert.ThrowsAsync<ArgumentException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.Automated));

        Assert.Equal(0, harness.Sonarr.GetSeriesCalls);
        Assert.Null(harness.Sonarr.DeletedSeriesId);
        Assert.Empty(harness.Seerr.Calls);
        Assert.Empty(harness.Audit.Entries);
    }

    [Fact]
    public async Task DeleteSeriesAsync_RejectsChangedIdentity()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tvdbId: 999)];

        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow));

        Assert.Null(harness.Sonarr.DeletedSeriesId);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.IdentityChanged, entry.Outcome);
        Assert.Equal(TvTestData.Item().Title, entry.Title);
    }

    [Fact]
    public async Task DeleteSeriesAsync_RejectsMissingStableIdentity()
    {
        var harness = new Harness();

        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, null, null, DeletionTrigger.SingleRow));

        Assert.Null(harness.Sonarr.DeletedSeriesId);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.IdentityChanged, entry.Outcome);
        Assert.Null(entry.TvdbId);
        Assert.Null(entry.TmdbId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_AuditsTheDeletionWithItsRankingContext()
    {
        var harness = new Harness();
        var ranked = RankedItem();

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.Bulk);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.Equal(DeletionMediaKind.Series, entry.MediaKind);
        Assert.Equal(DeletionTrigger.Bulk, entry.Trigger);
        Assert.Equal(7, entry.ManagerId);
        Assert.Equal(101, entry.TvdbId);
        Assert.Equal(201, entry.TmdbId);
        Assert.Equal(ranked.Title, entry.Title);
        Assert.True(entry.DeleteRequestSent);
        Assert.Equal(Now, entry.AttemptedUtc);

        Assert.Equal((await harness.Stores.GetCurrentAsync()).PolicyVersion, entry.RevalidationPolicyVersion);

        var ranking = Assert.IsType<DeletionAuditRanking>(entry.Ranking);
        Assert.Equal(harness.LatestRunId, ranking.RunId);
        Assert.Equal(ranked.PolicyVersion, ranking.PolicyVersion);
        Assert.Equal(ranked.TotalScore, ranking.TotalScore);
        Assert.NotEmpty(ranking.Contributions);

        Assert.Equal(ranked.Contributions.Select(c => (c.RuleId, c.WeightedValue)),
            ranking.Contributions.Select(c => (c.RuleId, c.WeightedValue)));
    }

    /// <summary>
    ///     Design 09 §5.5: revalidation re-evaluates the series with no requester summary, and the requester rule's
    ///     scoring finding is never a veto, so a deletion with the rule on is neither refused nor thrown. The rule's
    ///     contribution is per-user activity data and never reaches the audit row.
    /// </summary>
    [Fact]
    public async Task DeleteSeriesAsync_WithTheRequesterRuleOn_DeletesAndNeverAuditsItsContribution()
    {
        var harness = new Harness();

        harness.Stores.Policy = harness.Stores.Policy with
        {
            RuleSettings = harness
                .Stores
                .Policy
                .RuleSettings
                .Select(rule => rule with
                {
                    IsEnabled = true,
                })
                .ToArray(),
        };

        var ranked = RankedItem();

        harness.SetRankedItem(ranked with
        {
            Contributions =
            [
                .. ranked.Contributions,
                new(SeriesRuleIds.RequesterUnwatched,
                    "Requester has not watched",
                    1,
                    2,
                    2,
                    RequesterWatchText.NoneWatched),
            ],
            TotalScore = ranked.TotalScore + 2,
        });

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        var ranking = Assert.IsType<DeletionAuditRanking>(entry.Ranking);
        Assert.NotEmpty(ranking.Contributions);
        Assert.DoesNotContain(ranking.Contributions, c => c.RuleId == SeriesRuleIds.RequesterUnwatched);

        // The audited total leaves the requester rule out too, so the breakdown adds up to it.
        Assert.Equal(ranked.TotalScore!.Value, ranking.TotalScore!.Value, 10);
        Assert.Equal(ranking.Contributions.Sum(c => c.WeightedValue), ranking.TotalScore.Value, 10);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheSeriesIsNotRanked_AuditsTheSonarrTitleWithoutRankingContext()
    {
        var harness = new Harness();
        harness.SetRankedItem(null);

        await AssertRefusedAsync(harness);

        var entry = harness.Audit.Single();
        Assert.Equal("Synthetic", entry.Title);
        Assert.Null(entry.Ranking);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheAuditEntryCannotBeSaved_DoesNotDelete()
    {
        var harness = new Harness();
        harness.Audit.AddFailure = _ => new IOException("Disk full.");

        await Assert.ThrowsAsync<DeletionAuditUnavailableException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenSonarrHasNoTmdbId_AcceptsTheMetadataResolvedIdentity()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tmdbId: null)];

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenSonarrHasNoTvdbId_AcceptsTheMetadataResolvedIdentity()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tvdbId: null)];

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheResolvedTmdbIdentityChanged_DoesNotDelete()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tmdbId: null)];

        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 999, DeletionTrigger.SingleRow));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenSeriesIsContinuing_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(status: "continuing")];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("continuing-series", exception.Message);
    }

    [Theory]
    [InlineData(TvProtectionKind.Series, 101, null)]
    [InlineData(TvProtectionKind.Manual, 7, null)]
    [InlineData(TvProtectionKind.Person, 6, TvCreditRole.Cast)]
    [InlineData(TvProtectionKind.Company, 8, null)]
    [InlineData(TvProtectionKind.SonarrTag, 5, null)]
    public async Task DeleteSeriesAsync_WhenAnActiveRuleNowProtectsTheSeries_Refuses(
        TvProtectionKind kind,
        int externalId,
        TvCreditRole? role)
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tags: [5])];

        harness.Stores.Protections.Add(new()
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            ExternalId = externalId,
            Role = role,
            DisplayLabel = "Synthetic rule",
            IsActive = true,
        });

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains($"protected-{kind.ToString().ToLowerInvariant()}", exception.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task DeleteSeriesAsync_WhenASeasonRuleProtectsAnySeasonOfTheSeries_Refuses(int seasonNumber)
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series()];

        harness.Stores.Protections.Add(new()
        {
            Id = Guid.NewGuid(),
            Kind = TvProtectionKind.Season,
            ExternalId = 101,
            SeasonNumber = seasonNumber,
            DisplayLabel = "Synthetic season rule",
            IsActive = true,
        });

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("series-has-protected-season", exception.Message);
        Assert.Contains("A protected season blocks whole-series deletion", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenASeasonRuleNamesAnotherSeries_Deletes()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series()];

        harness.Stores.Protections.Add(new()
        {
            Id = Guid.NewGuid(),
            Kind = TvProtectionKind.Season,
            ExternalId = 999,
            SeasonNumber = 1,
            DisplayLabel = "Synthetic season rule",
            IsActive = true,
        });

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenAnEpisodeAiredRecently_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.Episodes = [Episode(airedUtc: Now.AddDays(-2))];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("latest-airing-grace", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheEpisodeFileInventoryIsInconsistent_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.Files = [];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("sonarr-series-incomplete", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTmdbMetadataCannotVerifyTheIdentity_Refuses()
    {
        var harness = new Harness();

        harness.Tmdb.ExternalIds = new()
        {
            Id = 202,
            TvdbId = 101,
        };

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("tmdb-tv-unavailable", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheCurrentPolicyNoLongerProtectsContinuingSeries_Deletes()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(status: "continuing")];

        harness.Stores.Policy = new()
        {
            ProtectContinuingSeries = false,
        };

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenSeriesIsMissingFromTheLatestTvRanking_Refuses()
    {
        var harness = new Harness();
        harness.SetRankedItem(null);

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("ranking-missing", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenRankingFoundEpisodeHistoryUnavailable_Refuses()
    {
        var harness = new Harness();

        harness.SetRankedItem(RankedItem() with
        {
            EpisodePlays = null,
            DistinctViewers = null,
            WatchAsOfUtc = null,
            WatchWindowStartUtc = null,
            EligibilityFindings = [new("watch-history-unavailable", "Complete TV episode history is unavailable.")],
        });

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("watch-history-unavailable", exception.Message);
        Assert.Contains("watch-stale", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenNoTvRankingHasCompleted_Refuses()
    {
        var harness = new Harness();
        harness.Stores.Runs.Clear();
        harness.Stores.Snapshots.Clear();

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("ranking-missing", exception.Message);
    }

    [Theory]
    [InlineData(-8)]
    [InlineData(1)]
    public async Task DeleteSeriesAsync_WhenRankingWatchDataIsStaleOrFutureDated_Refuses(int watchAgeOffsetDays)
    {
        var harness = new Harness();

        harness.SetRankedItem(RankedItem() with
        {
            WatchAsOfUtc = Now.AddDays(watchAgeOffsetDays),
        });

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("watch-stale", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenAnotherSonarrSeriesSharesTheIdentity_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(), Series(id: 8)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("identity-ambiguous", exception.Message);
    }

    [Fact]
    public async Task Seerr_ARequestMadeAfterTheRanking_RefusesDeletion()
    {
        var harness = SeerrHarness();
        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Tv(1, 201, 101, Now.AddDays(-1)));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("recently-requested: Requested in Seerr on", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Seerr_RuleOnAndTheReadFails_Refuses()
    {
        var harness = SeerrHarness();
        harness.Seerr.Failure = new InvalidDataException("Seerr request history was truncated.");

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("requests-unavailable:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Seerr_RuleOnAndSeerrNotConfigured_Refuses()
    {
        var harness = SeerrHarness();
        harness.Seerr.IsConfigured = false;

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("requests-unavailable:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Seerr_RuleOffAndSeerrUnreachable_DeletesWithoutCallingSeerr()
    {
        var harness = new Harness();
        harness.Seerr.IsConfigured = true;
        harness.Seerr.Failure = new HttpRequestException("Seerr is unreachable.");

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
        Assert.Empty(harness.Seerr.Calls);
    }

    [Fact]
    public async Task Seerr_LatestRequestOutsideTheWindow_DeletesAfterAWindowedRead()
    {
        var harness = SeerrHarness();
        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Tv(1, 201, 101, Now.AddDays(-91)));

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
        Assert.Equal([Now - TimeSpan.FromDays(90)], harness.Seerr.Calls);
    }

    [Fact]
    public async Task Seerr_CallerCancellationDuringTheRead_PropagatesAndIsAuditedAsCancelled()
    {
        var harness = SeerrHarness();
        using var cancellation = new CancellationTokenSource();
        harness.Seerr.OnRead = cancellation.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow, cancellationToken: cancellation.Token));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
        var audit = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, audit.Outcome);
        Assert.Equal(DeletionFailureCategory.Cancelled, audit.FailureCategory);
        Assert.False(audit.DeleteRequestSent);
    }

    [Fact]
    public async Task Seerr_IsReadBeforeTheFinalSonarrRead()
    {
        var harness = SeerrHarness();
        var sonarrReadsBeforeSeerr = -1;
        harness.Seerr.OnRead = () => sonarrReadsBeforeSeerr = harness.Sonarr.GetSeriesCalls;

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(0, sonarrReadsBeforeSeerr);
        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(-91, false)]
    public async Task Seerr_AConflictingIdentity_RefusesOnlyInsideTheWindow(int requestedDaysAgo, bool refused)
    {
        var harness = SeerrHarness();
        // TVDb 101 is this series, but the request's TMDb TV ID is another show's.
        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Tv(1, 999, 101, Now.AddDays(requestedDaysAgo)));

        if (refused)
        {
            var exception = await AssertRefusedAsync(harness);

            Assert.Contains(exception.Reasons,
                reason => reason.StartsWith("requests-identity-conflict:", StringComparison.Ordinal));
        }
        else
        {
            await harness
                .CreateService()
                .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

            Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
        }
    }

    [Fact]
    public async Task Seerr_AnUnverifiableSeries_Refuses()
    {
        var harness = SeerrHarness();
        // TMDb TV is unavailable, so the series has no TMDb TV ID, and a request in the window has no TVDb ID.
        harness.Sonarr.Series = [Series(tmdbId: null)];
        harness.Tmdb.Failure = new HttpRequestException("TMDb is unreachable.");
        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Tv(1, 555, null, Now.AddDays(-1)));

        var exception = await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, null, DeletionTrigger.SingleRow));

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("requests-unavailable:", StringComparison.Ordinal));
        Assert.Null(harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task Seerr_RefusalReasons_NeverNameTheRequester()
    {
        var harness = SeerrHarness();

        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Tv(1, 201, 101, Now.AddDays(-1),
            requesterId: 4242));

        var exception = await AssertRefusedAsync(harness);

        Assert.All(exception.Reasons,
            reason =>
            {
                Assert.DoesNotContain("Synthetic Requester", reason, StringComparison.Ordinal);
                Assert.DoesNotContain("4242", reason, StringComparison.Ordinal);
            });
    }

    [Fact]
    public async Task Revalidation_RecordsTheSeerrClearFlagRankingStartAndCatalog_FromWhatItLoaded()
    {
        var harness = new Harness();
        harness.Stores.Policy = harness.Stores.Policy with
        {
            ClearSeerrRecordAfterDeletion = true,
        };

        harness.Sonarr.Series = [Series(), Series(8, 102, 202)];

        var audit = new DeletionAuditContext(DeletionMediaKind.Series, 7, DeletionTrigger.SingleRow)
        {
            TvdbId = 101,
            TmdbId = 201,
        };

        await new SeriesDeletionRevalidator(new SonarrInventoryProvider(harness.Sonarr),
                new TvMetadataProvider(harness.Tmdb, harness.Stores),
                harness.Stores,
                harness.Stores,
                harness.Stores,
                harness.Seerr,
                new FrozenClock(Now))
            .RevalidateAsync(7, 101, 201, audit, CancellationToken.None);

        Assert.True(audit.ClearSeerrRecordAfterDeletion);

        // The run started an hour before its snapshot was evaluated; the earlier instant wins.
        Assert.Equal(Now.AddHours(-1), audit.RankingStartedUtc);

        Assert.Equal([7, 8], audit.SeriesCatalog!.Select(series => series.SonarrId));
        Assert.Contains(audit.SeriesCatalog!, series => series is { SonarrId: 7, TvdbId: 101, TmdbId: 201 });
        Assert.Contains(audit.SeriesCatalog!, series => series is { SonarrId: 8, TvdbId: 102, TmdbId: 202 });
    }

    // Design 09 PR 4: the whole-series delete path carries the Seerr clear.

    [Fact]
    public async Task DeleteSeriesAsync_WithTheClearFlagOn_ClearsTheSeriesSeerrRecordOnce_AfterTheDeletion()
    {
        var harness = ClearHarness();

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow, seerrClearConfirmed: true);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);

        Assert.Equal(["status", "history", "delete"], harness.SeerrClient.Calls);
        Assert.Equal([8_001], harness.SeerrClient.Deleted);
        Assert.False(harness.SeerrClient.DeleteTokens.Single().CanBeCanceled);

        var row = harness.Audit.FollowUps[entry.Id];
        Assert.Equal(SeerrClearState.Cleared, row.State);
        Assert.Equal(8_001, row.SeerrMediaId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WithTheClearFlagOff_NeverCallsSeerrForTheClear()
    {
        var harness = ClearHarness();
        harness.Stores.Policy = harness.Stores.Policy with
        {
            ClearSeerrRecordAfterDeletion = false,
        };

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow, seerrClearConfirmed: true);

        Assert.Equal(DeletionAuditOutcome.Deleted, harness.Audit.Single().Outcome);
        Assert.Empty(harness.Audit.FollowUps);
        Assert.Empty(harness.SeerrClient.Calls);
    }

    [Fact]
    public async Task DeleteSeriesAsync_AnUnknownClear_LeavesTheDeletionRecordedAsDeleted()
    {
        var harness = ClearHarness();
        harness.SeerrClient.DeleteFailure = FakeSeerrClearClient.TimedOut();

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow, seerrClearConfirmed: true);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.True(entry.DeleteRequestSent);

        var row = harness.Audit.FollowUps[entry.Id];
        Assert.Equal(SeerrClearState.Unknown, row.State);
        Assert.Equal(SeerrClearFailureCategory.Timeout, row.FailureCategory);
    }

    [Fact]
    public async Task DeleteSeriesAsync_AChangedIdentity_NeverCallsSeerrForTheClear()
    {
        var harness = ClearHarness();

        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 999, 999, DeletionTrigger.SingleRow, seerrClearConfirmed: true));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
        Assert.Empty(harness.Audit.FollowUps);
        Assert.Empty(harness.SeerrClient.Calls);
    }

    [Theory]
    [InlineData(DeletionTrigger.SingleRow)]
    [InlineData(DeletionTrigger.Bulk)]
    public async Task DeleteSeriesAsync_WithTheClearFlagOnButAConfirmationThatDidNotSayIt_NeverCallsSeerrForTheClear(
        DeletionTrigger trigger)
    {
        // The flag was turned on after the confirmation opened without the Seerr sentence: the deletion goes ahead,
        // and nothing is cleared.
        var harness = ClearHarness();

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, trigger, seerrClearConfirmed: false);

        Assert.Equal(DeletionAuditOutcome.Deleted, harness.Audit.Single().Outcome);
        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
        Assert.Empty(harness.Audit.FollowUps);
        Assert.Empty(harness.SeerrClient.Calls);
    }

    /// <summary>The clear flag on, and one old request for the series on Seerr media record 8001.</summary>
    private static Harness ClearHarness()
    {
        var harness = new Harness();
        harness.Stores.Policy = harness.Stores.Policy with
        {
            ClearSeerrRecordAfterDeletion = true,
        };

        harness.SeerrClient.Requests.Add(FakeSeerrClearClient.Tv(1, 201, 101, Now.AddDays(-200), 8_001));

        return harness;
    }

    private static Harness SeerrHarness()
    {
        var harness = new Harness();
        harness.Seerr.IsConfigured = true;

        harness.Stores.Policy = harness.Stores.Policy with
        {
            ProtectRecentlyRequestedSeries = true,
        };

        return harness;
    }

    private static async Task<DeletionRefusedException> AssertRefusedAsync(Harness harness)
    {
        var exception = await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
        Assert.NotEmpty(exception.Reasons);

        var audit = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Refused, audit.Outcome);
        Assert.Equal(exception.Reasons, audit.RefusalReasons);
        Assert.False(audit.DeleteRequestSent);

        return exception;
    }

    private static SonarrSeries Series(
        int id = 7,
        int? tvdbId = 101,
        int? tmdbId = 201,
        string status = "ended",
        IReadOnlyList<int>? tags = null) =>
        new()
        {
            Id = id,
            Title = "Synthetic",
            Status = status,
            TvdbId = tvdbId,
            TmdbId = tmdbId,
            Added = Now.AddYears(-2),
            Tags = tags ?? [],
        };

    private static SonarrEpisode Episode(DateTimeOffset? airedUtc = null) =>
        new()
        {
            Id = 1,
            SeriesId = 7,
            SeasonNumber = 1,
            EpisodeNumber = 1,
            AirDateUtc = airedUtc ?? Now.AddYears(-1),
            EpisodeFileId = 10,
            HasFile = true,
        };

    /// <summary>The series' item in the latest completed TV ranking, with fresh zero-play watch data.</summary>
    private static TvRankingItem RankedItem() =>
        TvTestData.Item() with
        {
            SonarrId = 7,
        };

    private sealed class Harness
    {
        public Harness() =>
            SetRankedItem(RankedItem());

        public Guid LatestRunId { get; private set; }

        public void SetRankedItem(TvRankingItem? item)
        {
            var runId = LatestRunId = Guid.NewGuid();

            Stores.Runs.Add(new()
            {
                RunId = runId,
                StartedUtc = Now.AddHours(-1),
                Status = RankingRunStatus.Completed,
                PolicyVersion = 1,
                Failures = [],
            });

            Stores.Snapshots[runId] = item is null
                ? []
                : [item];
        }

        public TvSonarrClient Sonarr { get; } = new()
        {
            Series = [Series()],
            Episodes = [Episode()],
            Files =
            [
                new()
                {
                    Id = 10,
                    SeriesId = 7,
                    Size = 1_000,
                    DateAdded = Now.AddYears(-1),
                },
            ],
        };

        public TvTmdbClient Tmdb { get; } = new();

        public TvMemoryStores Stores { get; } = new();

        public MemoryDeletionAuditStore Audit { get; } = new();

        public FakeSeerrRequestHistoryProvider Seerr { get; } = new();

        /// <summary>The client the Seerr clear reads and writes through; request protection reads <see cref="Seerr" />.</summary>
        public FakeSeerrClearClient SeerrClient { get; } = new();

        public SonarrSeriesManagementService CreateService() =>
            new(Sonarr,
                new SonarrInventoryProvider(Sonarr),
                new TvMetadataProvider(Tmdb, Stores),
                Stores,
                Stores,
                Stores,
                Seerr,
                new FrozenClock(Now),
                new DeletionAuditor(Audit,
                    new AllowingDeletionSessionGate(),
                    new DeletionTargetLocks(),
                    new LiveDeletionAttempts(),
                    new FrozenClock(Now),
                    NullLogger<DeletionAuditor>.Instance),
                SeerrClient);
    }
}
