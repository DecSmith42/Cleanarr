using System.Net;
using System.Text.Json;
using Cleanarr.Domain.Storage;
using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Radarr;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Tests.Deletion;
using Cleanarr.Application.Tmdb;
using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;
using Cleanarr.Domain.Time;
using Cleanarr.Radarr;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Radarr;

public sealed class RadarrMovieManagementServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DeleteMovieAsync_WhenStillEligibleAndUnprotected_Deletes()
    {
        var harness = new Harness();

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        Assert.Equal([42], harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_AutomatedTrigger_ThrowsBeforeAnySourceCallOrAuditEntry()
    {
        var harness = new Harness();

        await Assert.ThrowsAsync<ArgumentException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.Automated));

        Assert.Equal(0, harness.Client.GetMoviesCalls);
        Assert.Empty(harness.Client.DeletedMovieIds);
        Assert.Equal(0, harness.Metadata.Calls);
        Assert.Empty(harness.Seerr.Calls);
        Assert.Empty(harness.Audit.Entries);
    }

    [Fact]
    public async Task DeleteMovieAsync_TwoConcurrentDeletesOfOneMovie_SendOneDeleteAndAuditTheSecondAsIdentityChanged()
    {
        var harness = new Harness();
        var deleting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Client.DeleteGate = async () =>
        {
            deleting.TrySetResult();
            await releaseDelete.Task;
        };

        var first = harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        await deleting.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // A second tab deletes the same movie while the first DELETE is still in flight.
        var second = harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        await Task.Delay(TimeSpan.FromMilliseconds(100));
        Assert.False(second.IsCompleted);

        releaseDelete.TrySetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(30));

        var exception = await Assert.ThrowsAsync<DeletionIdentityChangedException>(() =>
            second.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Contains("no longer exists", exception.Message);
        Assert.Equal([42], harness.Client.DeletedMovieIds);

        Assert.Equal([DeletionAuditOutcome.Deleted, DeletionAuditOutcome.IdentityChanged],
            harness.Audit.Entries.Select(entry => entry.Outcome));
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRadarrIdNowBelongsToAnotherMovie_DoesNotDelete()
    {
        var harness = new Harness();
        harness.Client.Movies = [Movie(tmdbId: 604)];

        var exception = await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow));

        Assert.Contains("no longer matches", exception.Message);
        Assert.Empty(harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenMovieNoLongerExists_DoesNotDelete()
    {
        var harness = new Harness();
        harness.Client.Movies = [];

        var exception = await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow));

        Assert.Contains("no longer exists", exception.Message);
        Assert.Empty(harness.Client.DeletedMovieIds);
    }

    [Theory]
    [InlineData(ProtectionReason.AllowlistedMovie)]
    [InlineData(ProtectionReason.Manual)]
    public async Task DeleteMovieAsync_WhenMovieWasProtectedAfterTheRankingRun_RefusesWithoutDeleting(
        ProtectionReason reason)
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(reason, "603"));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains($"{reason}: TMDb movie ID 603", exception.Message);
        Assert.DoesNotContain("cannot be interpreted", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenCurrentCreditsMatchAProtectedPerson_Refuses()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedPerson, "31", nameof(CreditRole.Director)));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("Matches allowlisted TMDb person 31 in the Director role", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenActiveRulesDoNotMatchTheMovie_Deletes()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedMovie, "604"));
        harness.Rules.Add(Rule(ProtectionReason.Manual, "605"));
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedPerson, "31", nameof(CreditRole.Cast)));
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedCompany, "10"));
        harness.Rules.Add(Rule(ProtectionReason.RadarrTag, "5"));
        harness.Client.Movies = [Movie(tags: [4])];

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        Assert.Equal([42], harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenPersonRulesExistAndCreditsAreUnavailable_Refuses()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedPerson, "77", nameof(CreditRole.Cast)));
        harness.Metadata.Failure = new HttpRequestException("TMDb is unavailable.");

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(ProtectionReason.MissingRequiredData), exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenNoPersonOrCompanyRulesExist_DoesNotRequireCredits()
    {
        var harness = new Harness();
        harness.Metadata.Failure = new HttpRequestException("TMDb is unavailable.");

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        Assert.Equal([42], harness.Client.DeletedMovieIds);
        Assert.Equal(0, harness.Metadata.Calls);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenOnlyACompanyRuleExists_FetchesCreditsAndRefusesAMatch()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedCompany, "9"));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(ProtectionReason.AllowlistedCompany), exception.Message);
        Assert.Equal(1, harness.Metadata.Calls);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenAnActiveRuleCannotBeInterpreted_Refuses()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.AllowlistedPerson, "31", "Producer"));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("cannot be interpreted", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenAnImportListLookupTimesOut_RefusesInsteadOfPropagating()
    {
        var harness = new Harness();
        harness.Client.ImportListFailure = new TaskCanceledException("The request timed out.");

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("import-list membership is unavailable", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenTheCallerCancels_PropagatesCancellationWithoutDeleting()
    {
        var harness = new Harness();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        harness.Client.ImportListFailure = new OperationCanceledException(cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow, cancellationToken: cancellation.Token));

        Assert.Empty(harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRadarrNowTagsTheMovieWithAProtectionTag_Refuses()
    {
        var harness = new Harness();
        harness.Rules.Add(Rule(ProtectionReason.RadarrTag, "4"));
        harness.Client.Movies = [Movie(tags: [4])];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("Carries configured Radarr protection tag 4", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenMovieIsNowOnAnImportList_Refuses()
    {
        var harness = new Harness();
        harness.Client.ImportListTmdbIds = [603];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(ProtectionReason.RadarrList), exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenImportListMembershipIsUnavailable_Refuses()
    {
        var harness = new Harness();
        harness.Client.ImportListFailure = new HttpRequestException("Import lists are unavailable.");

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("import-list membership is unavailable", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenListProtectionIsDisabled_DoesNotRequireImportLists()
    {
        var harness = new Harness();
        harness.Policy = Policy() with
        {
            ProtectRadarrListMovies = false,
        };

        harness.Client.ImportListFailure = new HttpRequestException("Import lists are unavailable.");

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        Assert.Equal([42], harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenMovieNoLongerHasAFile_RefusesAsIneligible()
    {
        var harness = new Harness();
        harness.Client.Movies = [Movie(hasFile: false)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(EligibilityReason.NoFile), exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRadarrNowReportsARecentAddition_Refuses()
    {
        var harness = new Harness();
        harness.Client.Movies = [Movie(added: Now.AddDays(-2))];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(ProtectionReason.RecentlyAddedGracePeriod), exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenAnOldRadarrRecordHasARecentlyImportedFile_Refuses()
    {
        var harness = new Harness();
        harness.Client.Movies = [Movie(added: Now.AddYears(-3), fileImported: Now.AddDays(-2))];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(nameof(ProtectionReason.RecentlyAddedGracePeriod), exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRadarrDoesNotReportTheFileImportDate_Refuses()
    {
        var harness = new Harness();
        harness.Client.Movies = [Movie(fileImportDateKnown: false)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains($"{ProtectionReason.MissingRequiredData}: The date the movie was added", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRankingWatchDataIsStale_Refuses()
    {
        var harness = new Harness();
        harness.Snapshots[603] = Snapshot(calculatedAtUtc: Now.AddDays(-8));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("stale", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRankingWatchDataIsFutureDated_Refuses()
    {
        var harness = new Harness();
        harness.Snapshots[603] = Snapshot(calculatedAtUtc: Now.AddDays(1));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("dated in the future", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRankingWatchDataWasUnavailable_Refuses()
    {
        var harness = new Harness();
        harness.Snapshots[603] = Snapshot() with
        {
            DistinctViewersInLookback = null,
        };

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("Watch activity data is unavailable", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenMovieIsMissingFromTheLatestRanking_Refuses()
    {
        var harness = new Harness();
        harness.Snapshots.Clear();

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("latest completed ranking", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenTheRankingRecordedADifferentRadarrRecord_Refuses()
    {
        var harness = new Harness();
        harness.Snapshots[603] = Snapshot(radarrId: 41);

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("different Radarr record", exception.Message);
    }

    [Fact]
    public async Task DeleteMovieAsync_AuditsTheDeletionWithItsRankingContext()
    {
        var harness = new Harness();
        var snapshot = RankedSnapshot();
        harness.Snapshots[603] = snapshot;
        harness.Policy = Policy() with
        {
            PolicyVersion = 2,
        };

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.Bulk);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.Equal(DeletionMediaKind.Movie, entry.MediaKind);
        Assert.Equal(DeletionTrigger.Bulk, entry.Trigger);
        Assert.Equal(42, entry.ManagerId);
        Assert.Equal(603, entry.TmdbId);
        Assert.Null(entry.TvdbId);
        Assert.Equal("The Matrix (ranked)", entry.Title);
        Assert.Equal(2, entry.RevalidationPolicyVersion);
        Assert.True(entry.DeleteRequestSent);
        Assert.Equal(Now, entry.AttemptedUtc);
        Assert.Equal(Now, entry.CompletedUtc);

        var ranking = Assert.IsType<DeletionAuditRanking>(entry.Ranking);
        Assert.Equal(snapshot.RunId, ranking.RunId);
        Assert.Equal(1, ranking.PolicyVersion);
        Assert.Equal(snapshot.Score!.TotalScore, ranking.TotalScore);

        DeletionAuditScoreContribution[] expected =
        [
            new("audience-rating", "Audience rating", 0.5, 2, 1),
            new("time-since-added", "Time since added", 0.25, 1, 0.25),
        ];

        Assert.Equal(expected, ranking.Contributions);
    }

    /// <summary>
    ///     Design 09 §5.5 and §8.3: the requester rule's value is per-user activity data, so the audit copies every other
    ///     contribution and leaves it out of the total too, so the stored breakdown adds up and the value cannot be
    ///     derived.
    /// </summary>
    [Fact]
    public async Task DeleteMovieAsync_NeverAuditsTheRequesterRulesContribution()
    {
        var harness = new Harness();
        var ranked = RankedSnapshot();

        var snapshot = ranked with
        {
            Score = ranked.Score! with
            {
                Contributions =
                [
                    .. ranked.Score.Contributions,
                    new()
                    {
                        RuleId = ScoringRuleIds.RequesterUnwatched,
                        DisplayName = "Requester has not watched",
                        NormalizedValue = 1,
                        Weight = 3,
                        Explanation = RequesterWatchText.NoneWatched,
                    },
                ],
            },
        };

        harness.Snapshots[603] = snapshot;

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        var ranking = Assert.IsType<DeletionAuditRanking>(harness.Audit.Single().Ranking);
        Assert.Equal(["audience-rating", "time-since-added"], ranking.Contributions.Select(c => c.RuleId));
        Assert.Equal(4.25, snapshot.Score!.TotalScore, 10);
        Assert.Equal(1.25, ranking.TotalScore!.Value, 10);
        Assert.Equal(ranking.Contributions.Sum(c => c.WeightedValue), ranking.TotalScore.Value, 10);
    }

    [Fact]
    public async Task DeleteMovieAsync_AuditsTheRetainedTotalExactly_WhateverTheRequesterWeight()
    {
        var harness = new Harness();
        var ranked = RankedSnapshot();

        // Subtracting a weight this large from the ranked total would lose the other contributions to rounding.
        var snapshot = ranked with
        {
            Score = ranked.Score! with
            {
                Contributions =
                [
                    .. ranked.Score.Contributions,
                    new()
                    {
                        RuleId = ScoringRuleIds.RequesterUnwatched,
                        DisplayName = "Requester has not watched",
                        NormalizedValue = 1,
                        Weight = 1e17,
                        Explanation = RequesterWatchText.NoneWatched,
                    },
                ],
            },
        };

        harness.Snapshots[603] = snapshot;

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        var ranking = Assert.IsType<DeletionAuditRanking>(harness.Audit.Single().Ranking);
        Assert.Equal(1.25, ranking.TotalScore!.Value, 10);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenTheRadarrIdNowBelongsToAnotherMovie_AuditsTheRankedTitle()
    {
        var harness = new Harness();
        harness.Snapshots[603] = RankedSnapshot();
        harness.Client.Movies = [Movie(tmdbId: 604, title: "Another Movie")];

        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow));

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.IdentityChanged, entry.Outcome);
        Assert.Equal("The Matrix (ranked)", entry.Title);
        Assert.False(entry.DeleteRequestSent);
    }

    [Theory]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task DeleteMovieAsync_WhenTheDeleteIsRedirected_AuditsAFailureWithTheRequestSent(HttpStatusCode status)
    {
        // What the real client throws when a proxy answers the DELETE with a redirect to its login page.
        using var http = new HttpClient(new RedirectingHandler(status))
        {
            BaseAddress = new("https://radarr.example/"),
        };

        var redirected = await Assert.ThrowsAnyAsync<Exception>(() => new RadarrClient(http).DeleteMovieAsync(42));

        var harness = new Harness();
        harness.Client.DeleteFailure = redirected;

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow));

        Assert.Same(redirected, thrown);

        // Never Deleted: the outcome is unknown, so the entry says the request went out and needs review.
        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.Equal(DeletionFailureCategory.InvalidResponse, entry.FailureCategory);
        Assert.True(entry.DeleteRequestSent);
        Assert.Empty(harness.Client.DeletedMovieIds);
        Assert.DoesNotContain("login", JsonSerializer.Serialize(entry), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenTheMovieIsNotRanked_AuditsTheRadarrTitleWithoutRankingContext()
    {
        var harness = new Harness();
        harness.Snapshots.Clear();

        await AssertRefusedAsync(harness);

        var entry = harness.Audit.Single();
        Assert.Equal("The Matrix", entry.Title);
        Assert.Null(entry.Ranking);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenTheAuditEntryCannotBeSaved_DoesNotDelete()
    {
        var harness = new Harness();
        harness.Audit.AddFailure = _ => new IOException("Disk full.");

        await Assert.ThrowsAsync<DeletionAuditUnavailableException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow));

        Assert.Empty(harness.Client.DeletedMovieIds);
    }

    [Fact]
    public async Task DeleteMovieAsync_WhenRadarrRejectsTheDelete_AuditsAFailureAfterTheRequestWasSent()
    {
        var harness = new Harness();
        harness.Client.DeleteFailure = new HttpRequestException("Radarr movie deletion failed with HTTP status 500.");

        await Assert.ThrowsAsync<HttpRequestException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow));

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.Equal(DeletionFailureCategory.ServiceUnavailable, entry.FailureCategory);
        Assert.True(entry.DeleteRequestSent);
    }

    [Fact]
    public async Task Seerr_ARequestMadeAfterTheRanking_RefusesDeletion()
    {
        // The ranking saw no requests (the snapshot carries none); a request arrives one day before the delete.
        var harness = SeerrHarness();
        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Movie(1, 603, Now.AddDays(-1)));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith($"{ProtectionReason.RecentlyRequested}: Requested in Seerr on 2025-12-31",
                StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(SeerrReadFailures))]
    public async Task Seerr_RuleOnAndTheReadFails_Refuses(Exception failure)
    {
        var harness = SeerrHarness();
        harness.Seerr.Failure = failure;

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith($"{ProtectionReason.MissingRequiredData}: Seerr request history is unavailable",
                StringComparison.Ordinal));
    }

    public static TheoryData<Exception> SeerrReadFailures() =>
    [
        new HttpRequestException("Seerr is unreachable."),
        new InvalidDataException("Seerr request history was truncated."),
        new InvalidDataException("The Seerr API key cannot view every request."),
        new TaskCanceledException("The request timed out."),
    ];

    [Fact]
    public async Task Seerr_RuleOnAndSeerrNotConfigured_Refuses()
    {
        var harness = SeerrHarness();
        harness.Seerr.IsConfigured = false;

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith($"{ProtectionReason.MissingRequiredData}:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Seerr_RuleOffAndSeerrUnreachable_DeletesWithoutCallingSeerr()
    {
        var harness = new Harness();
        harness.Seerr.IsConfigured = true;
        harness.Seerr.Failure = new HttpRequestException("Seerr is unreachable.");

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        Assert.Equal([42], harness.Client.DeletedMovieIds);
        Assert.Empty(harness.Seerr.Calls);
    }

    [Fact]
    public async Task Seerr_LatestRequestOutsideTheWindow_DeletesAfterAWindowedRead()
    {
        var harness = SeerrHarness();
        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Movie(1, 603, Now.AddDays(-91)));
        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Movie(2, 603, Now.AddDays(-2),
            SeerrRequestState.Declined));

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        Assert.Equal([42], harness.Client.DeletedMovieIds);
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
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow, cancellationToken: cancellation.Token));

        Assert.Empty(harness.Client.DeletedMovieIds);
        var audit = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, audit.Outcome);
        Assert.Equal(DeletionFailureCategory.Cancelled, audit.FailureCategory);
        Assert.False(audit.DeleteRequestSent);
    }

    [Fact]
    public async Task Seerr_IsReadBeforeTheFinalRadarrRead()
    {
        var harness = SeerrHarness();
        var radarrReadsBeforeSeerr = -1;
        harness.Seerr.OnRead = () => radarrReadsBeforeSeerr = harness.Client.GetMoviesCalls;

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow);

        Assert.Equal(0, radarrReadsBeforeSeerr);
        Assert.Equal(1, harness.Client.GetMoviesCalls);
    }

    [Fact]
    public async Task Seerr_RefusalReasons_NeverNameTheRequester()
    {
        var harness = SeerrHarness();
        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Movie(1, 603, Now.AddDays(-1), requesterId: 4242));

        var exception = await AssertRefusedAsync(harness);

        Assert.All(exception.Reasons,
            reason =>
            {
                Assert.DoesNotContain("Synthetic Requester", reason, StringComparison.Ordinal);
                Assert.DoesNotContain("4242", reason, StringComparison.Ordinal);
            });
    }

    [Fact]
    public async Task Revalidation_RecordsTheSeerrClearFlagAndTheRankingStart_FromWhatItLoaded()
    {
        var harness = new Harness
        {
            Policy = Policy() with
            {
                ClearSeerrRecordAfterDeletion = true,
            },
        };

        var audit = new DeletionAuditContext(DeletionMediaKind.Movie, 42, DeletionTrigger.SingleRow)
        {
            TmdbId = 603,
        };

        await new MovieDeletionRevalidator(harness.Client,
                new FakeSnapshotStore(harness.Snapshots),
                new FakePolicyStore(harness.Policy),
                new FakeProtectionRuleStore(harness.Rules),
                new RadarrImportListProvider(harness.Client),
                harness.Metadata,
                new EligibilityEvaluator(),
                new MovieProtectionEvaluator(new ProtectionEvaluator()),
                harness.Seerr,
                new FrozenClock(Now))
            .RevalidateAsync(42, 603, audit, CancellationToken.None);

        Assert.True(audit.ClearSeerrRecordAfterDeletion);
        Assert.Equal(harness.Snapshots[603].CalculatedAtUtc, audit.RankingStartedUtc);
        Assert.Null(audit.SeriesCatalog);
    }

    // Design 09 PR 4: the movie delete path carries the Seerr clear.

    [Fact]
    public async Task DeleteMovieAsync_WithTheClearFlagOn_ClearsTheMoviesSeerrRecordOnce_AfterTheDeletion()
    {
        var harness = ClearHarness();

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow, seerrClearConfirmed: true);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.True(entry.DeleteRequestSent);
        Assert.Equal([42], harness.Client.DeletedMovieIds);

        Assert.Equal(["status", "history", "delete"], harness.SeerrClient.Calls);
        Assert.Equal([9_001], harness.SeerrClient.Deleted);
        Assert.False(harness.SeerrClient.DeleteTokens.Single().CanBeCanceled);

        var row = harness.Audit.FollowUps[entry.Id];
        Assert.Equal(SeerrClearState.Cleared, row.State);
        Assert.Equal(9_001, row.SeerrMediaId);
        Assert.Equal(1, row.PolicyVersion);
    }

    [Fact]
    public async Task DeleteMovieAsync_WithTheClearFlagOff_NeverCallsSeerrForTheClear()
    {
        var harness = ClearHarness();
        harness.Policy = harness.Policy with
        {
            ClearSeerrRecordAfterDeletion = false,
        };

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow, seerrClearConfirmed: true);

        Assert.Equal(DeletionAuditOutcome.Deleted, harness.Audit.Single().Outcome);
        Assert.Empty(harness.Audit.FollowUps);
        Assert.Empty(harness.SeerrClient.Calls);
    }

    [Fact]
    public async Task DeleteMovieAsync_WithSeerrUnconfigured_WritesNoClearRow()
    {
        var harness = ClearHarness();
        harness.SeerrClient.IsConfigured = false;

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow, seerrClearConfirmed: true);

        Assert.Equal(DeletionAuditOutcome.Deleted, harness.Audit.Single().Outcome);
        Assert.Empty(harness.Audit.FollowUps);
        Assert.Empty(harness.SeerrClient.Calls);
    }

    public static TheoryData<string, SeerrClearState, SeerrClearFailureCategory> FailedClears =>
        new()
        {
            { "forbidden", SeerrClearState.Failed, SeerrClearFailureCategory.PermissionDenied },
            { "timeout", SeerrClearState.Unknown, SeerrClearFailureCategory.Timeout },
        };

    [Theory]
    [MemberData(nameof(FailedClears))]
    public async Task DeleteMovieAsync_AFailedOrUnknownClear_LeavesTheDeletionRecordedAsDeleted(
        string failure,
        SeerrClearState state,
        SeerrClearFailureCategory category)
    {
        var harness = ClearHarness();
        harness.SeerrClient.DeleteFailure = failure == "forbidden"
            ? FakeSeerrClearClient.Forbidden()
            : FakeSeerrClearClient.TimedOut();

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow, seerrClearConfirmed: true);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.True(entry.DeleteRequestSent);
        Assert.Null(entry.FailureCategory);

        var row = harness.Audit.FollowUps[entry.Id];
        Assert.Equal(state, row.State);
        Assert.Equal(category, row.FailureCategory);
        Assert.Equal([9_001], harness.SeerrClient.Deleted);
    }

    [Fact]
    public async Task DeleteMovieAsync_ARefusedDeletion_NeverCallsSeerrForTheClear()
    {
        var harness = ClearHarness();
        harness.Client.Movies = [Movie(hasFile: false)];

        await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow, seerrClearConfirmed: true));

        Assert.Equal(DeletionAuditOutcome.Refused, harness.Audit.Single().Outcome);
        Assert.Empty(harness.Audit.FollowUps);
        Assert.Empty(harness.SeerrClient.Calls);
    }

    [Fact]
    public async Task DeleteMovieAsync_AFailedRadarrDelete_NeverCallsSeerrForTheClear()
    {
        var harness = ClearHarness();
        harness.Client.DeleteFailure = new HttpRequestException("Radarr returned HTTP status 500.",
            null,
            HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<HttpRequestException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow, seerrClearConfirmed: true));

        Assert.Equal(DeletionAuditOutcome.Failed, harness.Audit.Single().Outcome);
        Assert.Empty(harness.Audit.FollowUps);
        Assert.Empty(harness.SeerrClient.Calls);
    }

    [Fact]
    public async Task DeleteMovieAsync_ARequestMadeSinceTheRanking_IsKept()
    {
        var harness = ClearHarness();
        harness.SeerrClient.Requests.Add(FakeSeerrClearClient.Movie(2, 603, Now.AddMinutes(-30), 9_001));

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow, seerrClearConfirmed: true);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);

        var row = harness.Audit.FollowUps[entry.Id];
        Assert.Equal(SeerrClearState.Skipped, row.State);
        Assert.Equal(SeerrClearSkipReason.RequestedSinceRanking, row.Reason);
        Assert.Empty(harness.SeerrClient.Deleted);
    }

    [Theory]
    [InlineData(DeletionTrigger.SingleRow)]
    [InlineData(DeletionTrigger.Bulk)]
    public async Task DeleteMovieAsync_WithTheClearFlagOnButAConfirmationThatDidNotSayIt_NeverCallsSeerrForTheClear(
        DeletionTrigger trigger)
    {
        // The flag was turned on after the confirmation opened without the Seerr sentence: the deletion goes ahead,
        // and nothing is cleared.
        var harness = ClearHarness();

        await harness
            .CreateService()
            .DeleteMovieAsync(42, 603, trigger, seerrClearConfirmed: false);

        Assert.Equal(DeletionAuditOutcome.Deleted, harness.Audit.Single().Outcome);
        Assert.Equal([42], harness.Client.DeletedMovieIds);
        Assert.Empty(harness.Audit.FollowUps);
        Assert.Empty(harness.SeerrClient.Calls);
    }

    /// <summary>The clear flag on, and one old request for the movie on Seerr media record 9001.</summary>
    private static Harness ClearHarness()
    {
        var harness = new Harness();

        harness.Policy = harness.Policy with
        {
            ClearSeerrRecordAfterDeletion = true,
        };

        harness.SeerrClient.Requests.Add(FakeSeerrClearClient.Movie(1, 603, Now.AddDays(-200), 9_001));

        return harness;
    }

    private static Harness SeerrHarness()
    {
        var harness = new Harness();
        harness.Seerr.IsConfigured = true;

        harness.Policy = harness.Policy with
        {
            ProtectRecentlyRequestedMovies = true,
        };

        return harness;
    }

    private static async Task<DeletionRefusedException> AssertRefusedAsync(Harness harness)
    {
        var exception = await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow));

        Assert.Empty(harness.Client.DeletedMovieIds);
        Assert.NotEmpty(exception.Reasons);

        var audit = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Refused, audit.Outcome);
        Assert.Equal(exception.Reasons, audit.RefusalReasons);
        Assert.False(audit.DeleteRequestSent);

        return exception;
    }

    private static RankingSnapshot RankedSnapshot()
    {
        var snapshot = Snapshot();

        return snapshot with
        {
            MovieTitle = "The Matrix (ranked)",
            Score = snapshot.Score! with
            {
                Contributions =
                [
                    new()
                    {
                        RuleId = "audience-rating",
                        DisplayName = "Audience rating",
                        NormalizedValue = 0.5,
                        Weight = 2,
                        Explanation = "Rated 5/10.",
                    },
                    new()
                    {
                        RuleId = "time-since-added",
                        DisplayName = "Time since added",
                        NormalizedValue = 0.25,
                        Weight = 1,
                        Explanation = "Added two years ago.",
                    },
                ],
            },
        };
    }

    private static RadarrMovie Movie(
        int tmdbId = 603,
        bool hasFile = true,
        DateTimeOffset? added = null,
        IReadOnlyList<int>? tags = null,
        DateTimeOffset? fileImported = null,
        bool fileImportDateKnown = true,
        string title = "The Matrix") =>
        new()
        {
            Id = 42,
            TmdbId = tmdbId,
            Title = title,
            Year = 1999,
            HasFile = hasFile,
            SizeOnDisk = hasFile
                ? 1_000
                : 0,
            MovieFile = hasFile
                ? new()
                {
                    Size = 1_000,
                    DateAdded = fileImportDateKnown
                        ? fileImported ?? Now.AddYears(-2)
                        : null,
                }
                : null,
            ReleaseDate = Now.AddYears(-5),
            Added = added ?? Now.AddYears(-2),
            Tags = tags ?? [],
        };

    private static RankingSnapshot Snapshot(DateTimeOffset? calculatedAtUtc = null, int radarrId = 42)
    {
        var asOfUtc = calculatedAtUtc ?? Now.AddHours(-1);

        return new()
        {
            RunId = Guid.NewGuid(),
            Movie = new()
            {
                TmdbId = 603,
                RadarrId = radarrId,
            },
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.NotProtected(),
            Score = new()
            {
                Contributions = [],
                PolicyVersion = 1,
                CalculatedAtUtc = asOfUtc,
            },
            ReclaimableBytes = 1_000,
            DistinctViewersInLookback = 0,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                [RankingInputGatherer.SourceNames.Radarr] = asOfUtc,
                [RankingInputGatherer.SourceNames.Tautulli] = asOfUtc,
                [RankingInputGatherer.SourceNames.Tmdb] = asOfUtc,
            },
            PolicyVersion = 1,
            CalculatedAtUtc = asOfUtc,
        };
    }

    private static ScoringPolicyContext Policy() =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
            FreeSpaceBufferBytes = 0,
        };

    private static ProtectionRuleDefinition Rule(ProtectionReason reason, string externalId, string? role = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            Reason = reason,
            ExternalId = externalId,
            DisplayLabel = $"{reason} {externalId}",
            Role = role,
            IsActive = true,
            CreatedUtc = Now,
            UpdatedUtc = Now,
        };

    private sealed class Harness
    {
        public FakeClient Client { get; } = new();

        public Dictionary<int, RankingSnapshot> Snapshots { get; } = new()
        {
            [603] = Snapshot(),
        };

        public ScoringPolicyContext Policy { get; set; } = RadarrMovieManagementServiceTests.Policy();

        public List<ProtectionRuleDefinition> Rules { get; } = [];

        public FakeMetadataProvider Metadata { get; } = new();

        public MemoryDeletionAuditStore Audit { get; } = new();

        /// <summary>Shared by every service this harness creates, as the singleton is in the application.</summary>
        public DeletionTargetLocks Locks { get; } = new();

        public FakeSeerrRequestHistoryProvider Seerr { get; } = new();

        /// <summary>The client the Seerr clear reads and writes through; request protection reads <see cref="Seerr" />.</summary>
        public FakeSeerrClearClient SeerrClient { get; } = new();

        public RadarrMovieManagementService CreateService() =>
            new(Client,
                new FakeSnapshotStore(Snapshots),
                new FakePolicyStore(Policy),
                new FakeProtectionRuleStore(Rules),
                new RadarrImportListProvider(Client),
                Metadata,
                new EligibilityEvaluator(),
                new MovieProtectionEvaluator(new ProtectionEvaluator()),
                Seerr,
                new FrozenClock(Now),
                new DeletionAuditor(Audit,
                    new AllowingDeletionSessionGate(),
                    Locks,
                    new LiveDeletionAttempts(),
                    new FrozenClock(Now),
                    NullLogger<DeletionAuditor>.Instance),
                SeerrClient);
    }

    /// <summary>Answers every request with a redirect to a login page, as a handler that does not follow it reports.</summary>
    private sealed class RedirectingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status)
            {
                RequestMessage = request,
            };

            response.Headers.Location = new("https://proxy.example/login");

            return Task.FromResult(response);
        }
    }

    private sealed class FakeClient : IRadarrClient
    {
        public IReadOnlyList<RadarrMovie> Movies { get; set; } = [Movie()];

        public IReadOnlyList<int> ImportListTmdbIds { get; set; } = [];

        public Exception? ImportListFailure { get; set; }

        public List<int> DeletedMovieIds { get; } = [];

        public Exception? DeleteFailure { get; set; }

        /// <summary>Awaited before a DELETE completes, which then removes the movie from <see cref="Movies" />.</summary>
        public Func<Task>? DeleteGate { get; set; }

        public Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public int GetMoviesCalls { get; private set; }

        public Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default)
        {
            GetMoviesCalls++;

            return Task.FromResult(Movies.ToArray());
        }

        public Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default) =>
            ImportListFailure is null
                ? Task.FromResult(ImportListTmdbIds
                    .Select(tmdbId => new RadarrImportListMovie
                    {
                        TmdbId = tmdbId,
                    })
                    .ToArray())
                : Task.FromException<RadarrImportListMovie[]>(ImportListFailure);

        public Task<RadarrMediaManagementSettings> GetMediaManagementSettingsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default)
        {
            if (DeleteFailure is not null)
                throw DeleteFailure;

            if (DeleteGate is { } gate)
            {
                await gate();
                Movies = [.. Movies.Where(movie => movie.Id != movieId)];
            }

            DeletedMovieIds.Add(movieId);
        }
    }

    private sealed class FakeSnapshotStore(IReadOnlyDictionary<int, RankingSnapshot> snapshots) : IRankingSnapshotStore
    {
        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots,
            IReadOnlyDictionary<int, StorageAllocation> allocations,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<int, StorageAllocation>> GetAllocationsAsync(
            Guid runId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshotsToSave,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Deletion must look up only the target movie's snapshot.");

        public Task<RankingSnapshot?> GetLatestForMovieAsync(
            int tmdbId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshots.GetValueOrDefault(tmdbId));
    }

    private sealed class FakePolicyStore(ScoringPolicyContext policy) : IScoringPolicyStore
    {
        public Task<ScoringPolicyDefinition> GetCurrentDefinitionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScoringPolicyDefinition
            {
                Policy = policy,
                RuleSettings = [],
            });

        public Task<ScoringPolicyDefinition> SaveNewVersionAsync(
            ScoringPolicyContext newPolicy,
            IReadOnlyList<ScoringRuleSetting> ruleSettings,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProtectionRuleStore(IReadOnlyList<ProtectionRuleDefinition> rules) : IProtectionRuleStore
    {
        public Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveRulesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(rules);

        public Task<ProtectionRuleDefinition> AddOrUpdateAsync(
            ProtectionRuleDefinition rule,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeMetadataProvider : ITmdbMovieMetadataProvider
    {
        public Exception? Failure { get; set; }

        public int Calls { get; private set; }

        public Task<MovieCredits> GetCreditsAsync(int tmdbMovieId, CancellationToken cancellationToken = default)
        {
            Calls++;

            return Failure is null
                ? Task.FromResult(new MovieCredits
                {
                    People =
                    [
                        new()
                        {
                            TmdbPersonId = 31,
                            DisplayName = "Synthetic Director",
                            Role = CreditRole.Director,
                        },
                    ],
                    ProductionCompanyTmdbIds = [9],
                })
                : Task.FromException<MovieCredits>(Failure);
        }
    }
}
