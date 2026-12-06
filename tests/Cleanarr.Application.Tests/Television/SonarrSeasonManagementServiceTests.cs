using Cleanarr.Seerr;
using System.Net;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Deletion;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Domain.Time;
using Cleanarr.Sonarr;
using Cleanarr.Tautulli;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Television;

/// <summary>
///     <see cref="SonarrSeasonManagementService" /> (design 06 PR 5): revalidation refusals that send nothing, the stepped
///     attempt through the real <see cref="DeletionAuditor" />, the step rechecks, retry and the preflight. The fixture
///     is series 7 (TVDb 101, TMDb 201) with season 1 owning files 10, 11 and 12 (file 12 holds two episodes) and one
///     episode with no file, and season 2 owning files 20 and 21.
/// </summary>
public sealed partial class SonarrSeasonManagementServiceTests
{
    private static DateTimeOffset Now => TvTestData.Now;

    private static readonly int[] SeasonOneFiles = [10, 11, 12];

    private static readonly int[] SeasonOneEpisodes = [1, 2, 3, 4, 5];

    // ---- Happy path and trigger ----

    [Fact]
    public async Task DeleteSeasonAsync_WhenStillEligible_UnmonitorsThenDeletesEachOwnedFileInAscendingOrder()
    {
        var harness = new Harness();

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.True(result.OutcomeRecorded);
        Assert.Null(result.FailureCategory);
        Assert.Equal(DeletionStepState.Succeeded, result.UnmonitorState);
        Assert.Equal(new SeasonFileStepCounts(3, 3, 0, 0, 0), result.Files);
        Assert.Equal(0, result.PostCheckRemainingFileCount);
        Assert.Equal(0, result.PostCheckNewFileCount);

        Assert.Equal(SeasonOneFiles, harness.Sonarr.DeleteRequests);
        Assert.Equal([SeasonOneEpisodes], harness.Sonarr.MonitorRequests);
        Assert.DoesNotContain(harness.Sonarr.Files, file => SeasonOneFiles.Contains(file.Id));
        Assert.Equal([20, 21], harness.Sonarr.Files.Select(file => file.Id));
    }

    [Fact]
    public async Task DeleteSeasonAsync_AuditsTheSeasonEntryWithSettingsMonitoringAndSeasonRankingContext()
    {
        var harness = new Harness();
        var rankedSeason = harness.RankedSeasonRow(1);

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        var entry = harness.Audit.Single();
        Assert.Equal(result.AuditId, entry.Id);
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.Equal(DeletionMediaKind.Season, entry.MediaKind);
        Assert.Equal(DeletionTrigger.SingleRow, entry.Trigger);
        Assert.Equal(7, entry.ManagerId);
        Assert.Equal(101, entry.TvdbId);
        Assert.Equal(201, entry.TmdbId);
        Assert.Equal(1, entry.SeasonNumber);
        Assert.Equal(DeletionMonitoringChoice.UnmonitorSeasonEpisodes, entry.MonitoringChoice);
        Assert.True(entry.RecycleBinConfigured);
        Assert.False(entry.SonarrAutoUnmonitor);
        Assert.True(entry.DeleteRequestSent);
        Assert.True(entry.AttemptedUtc >= Now);
        Assert.NotNull(entry.CompletedUtc);
        Assert.Equal(harness.RankedSeries.Title, entry.Title);
        Assert.Equal(harness.Stores.Policy.PolicyVersion, entry.RevalidationPolicyVersion);
        Assert.Equal(0, entry.PostCheckRemainingFileCount);
        Assert.Equal(0, entry.PostCheckNewFileCount);

        var ranking = Assert.IsType<DeletionAuditRanking>(entry.Ranking);
        Assert.Equal(harness.RunId, ranking.RunId);
        Assert.Equal(rankedSeason.PolicyVersion, ranking.PolicyVersion);
        Assert.Equal(rankedSeason.TotalScore, ranking.TotalScore);

        Assert.Equal(rankedSeason.Contributions.Select(c => (c.RuleId, c.WeightedValue)),
            ranking.Contributions.Select(c => (c.RuleId, c.WeightedValue)));

        Assert.Collection(entry.Steps,
            step =>
            {
                Assert.Equal(DeletionStepKind.UnmonitorEpisodes, step.Kind);
                Assert.Equal(5, step.EpisodeCount);
                Assert.Null(step.EpisodeFileId);
                Assert.Equal(DeletionStepState.Succeeded, step.State);
            },
            step => AssertFileStep(step, 10, 1000, DeletionStepState.Succeeded),
            step => AssertFileStep(step, 11, 1100, DeletionStepState.Succeeded),
            step => AssertFileStep(step, 12, 1200, DeletionStepState.Succeeded));
    }

    [Fact]
    public async Task DeleteSeasonAsync_AutomatedTrigger_ThrowsBeforeAnySourceCallOrAuditEntry()
    {
        var harness = new Harness();

        await Assert.ThrowsAsync<ArgumentException>(() => harness
            .CreateService()
            .DeleteSeasonAsync(Request() with
            {
                Trigger = DeletionTrigger.Automated,
            }));

        Assert.Empty(harness.Sonarr.Calls);
        Assert.Empty(harness.Seerr.Calls);
        Assert.Empty(harness.Audit.Entries);
    }

    // ---- Identity and ranking ----

    [Fact]
    public async Task DeleteSeasonAsync_WhenSonarrReportsAnotherTvdbId_IsIdentityChanged()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tvdbId: 999)];

        await AssertIdentityChangedAsync(harness);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheRequestNamesAnotherTvdbId_IsIdentityChanged()
    {
        var harness = new Harness();

        await AssertIdentityChangedAsync(harness,
            Request() with
            {
                SeriesTvdbId = 999,
            });
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheRankedSeasonRowNamesAnotherTvdbId_IsIdentityChanged()
    {
        var harness = new Harness();

        harness.SetRanking(harness.RankedSeries,
            harness.RankedSeasonRow(1) with
            {
                SeriesTvdbId = 555,
            });

        await AssertIdentityChangedAsync(harness);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheSeasonNoLongerExistsInSonarr_IsIdentityChanged()
    {
        var harness = new Harness();
        var ranked = harness.RankedSeasonRow(1);

        foreach (var fileId in SeasonOneFiles)
            harness.Sonarr.RemoveFile(fileId);

        harness.Sonarr.Episodes.RemoveAll(episode => episode.SeasonNumber == 1);
        harness.SetRanking(harness.RankedSeries, ranked, harness.RankedSeasonRow(2));

        await AssertIdentityChangedAsync(harness);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeleteSeasonAsync_WithoutAStableSeasonKey_IsIdentityChanged(int tvdbId)
    {
        var harness = new Harness();

        await AssertIdentityChangedAsync(harness,
            Request() with
            {
                SeriesTvdbId = tvdbId,
            });
    }

    [Fact]
    public async Task DeleteSeasonAsync_WithANegativeSeasonNumber_IsIdentityChanged()
    {
        var harness = new Harness();

        await AssertIdentityChangedAsync(harness,
            Request() with
            {
                SeasonNumber = -1,
            });
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheSeasonIsNotInTheLatestRanking_Refuses()
    {
        var harness = new Harness();
        harness.SetRanking(harness.RankedSeries, harness.RankedSeasonRow(2));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("ranking-missing:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheSeriesIsNotInTheLatestRanking_RefusesThroughTheSharedRevalidator()
    {
        var harness = new Harness();
        harness.SetRanking(null, harness.RankedSeasonRow(1));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("ranking-missing:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(-8)]
    [InlineData(1)]
    public async Task DeleteSeasonAsync_WhenTheSeriesWatchIsStaleOrFutureDated_RefusesWithWatchStale(int days)
    {
        var harness = new Harness();

        harness.SetRanking(harness.RankedSeries with
            {
                WatchAsOfUtc = Now.AddDays(days),
            },
            harness.RankedSeasonRow(1));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("watch-stale:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheRankedSeasonWatchIsUnavailable_RefusesWithSeasonWatchStale()
    {
        var harness = new Harness();

        harness.SetRanking(harness.RankedSeries,
            harness.RankedSeasonRow(1) with
            {
                EpisodePlays = null,
                DistinctViewers = null,
                WatchWindowStartUtc = null,
            });

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("season-watch-stale:", StringComparison.Ordinal));

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("season-watch-unavailable:", StringComparison.Ordinal));

        Assert.DoesNotContain(exception.Reasons, reason => reason.StartsWith("watch-stale:", StringComparison.Ordinal));

        // With no ranked season watch to compare against, Tautulli is not read again.
        Assert.Equal(0, harness.Tautulli.HistoryCalls);
    }

    [Fact]
    public async Task DeleteSeasonAsync_CarriesTheRankedSeasonWatchFindingsForward()
    {
        var harness = new Harness();

        harness.SetRanking(harness.RankedSeries,
            harness.RankedSeasonRow(1) with
            {
                EpisodePlays = null,
                DistinctViewers = null,
                WatchWindowStartUtc = null,
                EligibilityFindings =
                [
                    new("watch-season-numbering-unverified", "Plex and Sonarr season numbering could not be verified."),
                ],
            });

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("watch-season-numbering-unverified:", StringComparison.Ordinal));
    }

    // ---- Protections and series-level findings (shared revalidator) ----

    [Theory]
    [InlineData(TvProtectionKind.Series, 101, null)]
    [InlineData(TvProtectionKind.Manual, 7, null)]
    [InlineData(TvProtectionKind.Person, 6, TvCreditRole.Cast)]
    [InlineData(TvProtectionKind.Company, 8, null)]
    [InlineData(TvProtectionKind.SonarrTag, 5, null)]
    public async Task DeleteSeasonAsync_WhenASeriesLevelRuleProtectsTheSeries_Refuses(
        TvProtectionKind kind,
        int externalId,
        TvCreditRole? role)
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tags: [5])];
        harness.Stores.Protections.Add(Rule(kind, externalId, role: role));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith($"protected-{kind.ToString().ToLowerInvariant()}:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenASeasonRuleProtectsThisSeason_RefusesWithProtectedSeason()
    {
        var harness = new Harness();
        harness.Stores.Protections.Add(Rule(TvProtectionKind.Season, 101, 1));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("protected-season:", StringComparison.Ordinal));

        Assert.DoesNotContain(exception.Reasons,
            reason => reason.StartsWith("series-has-protected-season:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenASeasonRuleProtectsAnotherSeasonOfTheSeries_Deletes()
    {
        var harness = new Harness();
        harness.Stores.Protections.Add(Rule(TvProtectionKind.Season, 101, 2));

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(SeasonOneFiles, harness.Sonarr.DeleteRequests);
    }

    [Fact]
    public async Task DeleteSeasonAsync_Specials_AreRefusedByDefault()
    {
        var harness = new Harness();
        harness.Sonarr.Episodes.Add(new(8, 0, 1, Now.AddYears(-1), 30));
        harness.Sonarr.Files.Add(new(30, 300, Now.AddYears(-1), 0));
        harness.SetRanking(harness.RankedSeries, harness.RankedSeasonRow(0), harness.RankedSeasonRow(1));

        var exception = await AssertRefusedAsync(harness,
            Request() with
            {
                SeasonNumber = 0,
            });

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("season-specials-protected:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheSeriesIsContinuing_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(status: "continuing")];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("continuing-series:", StringComparison.Ordinal));

        // A season entry never records the series' ranking, even when the series checks refuse it.
        Assert.Null(harness.Audit.Single().Ranking);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenSeerrHasARecentRequestWithTheRuleOn_Refuses()
    {
        var harness = new Harness();
        harness.Seerr.IsConfigured = true;

        harness.Stores.Policy = harness.Stores.Policy with
        {
            ProtectRecentlyRequestedSeries = true,
        };

        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Tv(1, 201, 101, Now.AddDays(-1)));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("recently-requested: Requested in Seerr on", StringComparison.Ordinal));

        Assert.NotEmpty(harness.Seerr.Calls);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenAnotherSeasonHasAStoredEpisodeAiringInTheFuture_IgnoresTheExcludedSeriesFinding()
    {
        var harness = new Harness();
        harness.Sonarr.Episodes.Single(episode => episode.Id == 7).AirDateUtc = Now.AddDays(10);

        // The whole-series path refuses on the same finding, so the season path is the one that drops it.
        var series = await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateSeriesService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow));

        Assert.Contains(series.Reasons, reason => reason.StartsWith("airing-future:", StringComparison.Ordinal));

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(SeasonOneFiles, harness.Sonarr.DeleteRequests);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenAnotherSeasonsFileHasNoAdditionTime_IgnoresTheExcludedSeriesFinding()
    {
        var harness = new Harness();
        harness.Sonarr.Files.Single(file => file.Id == 21).DateAdded = null;

        var series = await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateSeriesService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow));

        Assert.Contains(series.Reasons, reason => reason.StartsWith("addition-unknown:", StringComparison.Ordinal));

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
    }

    [Theory]
    [InlineData("airing-future", "season-airing-future")]
    [InlineData("airing-unknown", "season-airing-unknown")]
    [InlineData("addition-unknown", "season-addition-unknown")]
    [InlineData("shared-file", "season-file-spans-seasons")]
    [InlineData("series-type", "season-series-type-unsupported")]
    public async Task DeleteSeasonAsync_WhenASeasonOnlyFindingApplies_Refuses(string change, string code)
    {
        var harness = new Harness();

        switch (change)
        {
            case "airing-future":
                // Episode 5 has no file, so the series has no airing-future finding of its own.
                harness.Sonarr.Episodes.Single(episode => episode.Id == 5).AirDateUtc = Now.AddDays(10);

                break;
            case "airing-unknown":
                harness.Sonarr.Episodes.Single(episode => episode.Id == 5).AirDateUtc = null;

                break;
            case "addition-unknown":
                harness.Sonarr.Files.Single(file => file.Id == 11).DateAdded = null;

                break;
            case "shared-file":
                // An episode of season 2 now also points at file 12, which season 1 therefore no longer owns.
                harness.Sonarr.Episodes.Add(new(9, 2, 3, Now.AddYears(-1), 12));

                break;
            default:
                harness.Sonarr.Series =
                [
                    new()
                    {
                        Id = 7,
                        Title = "Synthetic",
                        Status = "ended",
                        SeriesType = "anime",
                        TvdbId = 101,
                        TmdbId = 201,
                        Added = Now.AddYears(-2),
                    },
                ];

                break;
        }

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith($"{code}:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheSeasonOwnsAFileTheConfirmationDidNotCount_Refuses()
    {
        // A ranking that completed while the dialog was open saw file 12, but the dialog counted only 10 and 11.
        var harness = new Harness();

        var exception = await AssertRefusedAsync(harness,
            Request() with
            {
                ConfirmedFileIds = [10, 11],
            });

        Assert.Equal(
        [
            "season-files-changed-since-confirmation: Sonarr has files in this season that the confirmation did not " +
            "count; confirm again.",
        ], exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheConfirmationCountedMoreFilesThanRemain_DeletesTheRemainingFiles()
    {
        var harness = new Harness();

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request() with
            {
                ConfirmedFileIds = [9, 10, 11, 12],
            });

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal([10, 11, 12], harness.Sonarr.DeletedFileIds);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheCurrentLookbackIsLongerThanTheRankedWatchWindow_Refuses()
    {
        var harness = new Harness();

        harness.Stores.Policy = harness.Stores.Policy with
        {
            WatchLookbackWindow = harness.Stores.Policy.WatchLookbackWindow * 3,
        };

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith($"scoring-{Cleanarr.Domain.Television.SeasonRuleIds.EpisodePlays}:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenSeasonCleanupIsDisabledInThePolicy_Refuses()
    {
        var harness = new Harness();

        harness.Stores.Policy = harness.Stores.Policy with
        {
            Season = harness.Stores.Policy.Season with
            {
                EnableSeasonCandidates = false,
            },
        };

        var exception = await AssertRefusedAsync(harness);

        Assert.Equal(["season-cleanup-disabled: Season cleanup is disabled in the TV policy."], exception.Reasons);
    }

    // ---- Watch recheck (design 06 O5, PR 6c) ----

    [Fact]
    public async Task DeleteSeasonAsync_WithNoPlaysSinceTheRanking_ReadsHistoryFromADayBeforeItAndDeletes()
    {
        var harness = new Harness();
        harness.Tautulli.Rows = [TvTestData.SeasonRow(1, 1, 1, daysAgo: 3)];

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(1, harness.Tautulli.HistoryCalls);

        // The ranked watch is as of Now; a session that spanned it is dated by its start.
        Assert.Equal(Now - SeasonWatchRecheck.SpanningSessionMargin, harness.Tautulli.LastHistorySince);
        Assert.Equal(TimeSpan.Zero, harness.Tautulli.LastHistorySince!.Value.Offset);
        Assert.Equal(0, harness.Tautulli.MetadataCalls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task DeleteSeasonAsync_WhenTheSeasonWasPlayedSinceTheRanking_RefusesWithNothingSent(int user)
    {
        var harness = new Harness();
        WithPlexShow(harness);
        harness.Tautulli.Rows = [NewRow(1, season: 1, episode: 2, user: user)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.WatchedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenAnotherSeasonWasPlayedSinceTheRanking_Deletes()
    {
        var harness = new Harness();
        WithPlexShow(harness);
        harness.Tautulli.Rows = [NewRow(1, season: 2, episode: 1)];

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);

        // The row was attributed through the numbering proof, not by its season number alone.
        Assert.True(harness.Tautulli.ChildrenCalls > 0);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenASessionThatSpannedTheRankingPlayedTheSeason_Refuses()
    {
        var harness = new Harness();
        WithPlexShow(harness);

        harness.Tautulli.Rows =
        [
            TvTestData.SeasonRow(1, 1, 1) with
            {
                Date = Now
                    .AddHours(-2)
                    .ToUnixTimeSeconds(),
                Stopped = Now
                    .AddMinutes(10)
                    .ToUnixTimeSeconds(),
            },
        ];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.WatchedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenAPlayStoppedBeforeTheRanking_IgnoresItAndDeletes()
    {
        var harness = new Harness();

        harness.Tautulli.Rows =
        [
            TvTestData.SeasonRow(1, 1, 1) with
            {
                Date = Now
                    .AddHours(-2)
                    .ToUnixTimeSeconds(),
                Stopped = Now
                    .AddHours(-1)
                    .ToUnixTimeSeconds(),
            },
        ];

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(0, harness.Tautulli.MetadataCalls);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenAPlayBeforeTheRankingHasNoStopTime_CountsItAsNew()
    {
        var harness = new Harness();
        WithPlexShow(harness);

        harness.Tautulli.Rows =
        [
            TvTestData.SeasonRow(1, 1, 1) with
            {
                Date = Now
                    .AddHours(-2)
                    .ToUnixTimeSeconds(),
            },
        ];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.WatchedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenOnlyAnotherShowWasPlayedSinceTheRanking_Deletes()
    {
        var harness = new Harness();
        harness.Tautulli.Shows[60] = TvTestData.Show(60, tmdbId: 999);
        harness.Tautulli.Rows = [NewRow(1, season: 1, episode: 1, key: 60)];

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(0, harness.Tautulli.ChildrenCalls);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenShowMetadataFails_ResolvesTheShowByTheRowGuids()
    {
        var harness = new Harness();
        harness.Tautulli.AddShowChildren(50, StoredEpisodes);

        harness.Tautulli.Rows =
        [
            NewRow(1, season: 1, episode: 1) with
            {
                Guid = "com.plexapp.agents.thetvdb://101/1/1?lang=en",
            },
        ];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.WatchedReason, exception.Reasons);
        Assert.Equal(1, harness.Tautulli.MetadataCalls);
    }

    [Theory]
    [MemberData(nameof(HistoryFailures))]
    public async Task DeleteSeasonAsync_WhenTautulliHistoryCannotBeRead_RefusesAsUnavailable(Exception failure)
    {
        var harness = new Harness();
        harness.Tautulli.Failure = failure;

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnavailableReason, exception.Reasons);
        Assert.All(exception.Reasons, reason => Assert.DoesNotContain("Synthetic", reason, StringComparison.Ordinal));
    }

    public static TheoryData<Exception> HistoryFailures() =>
    [
        new HttpRequestException("Synthetic transport failure."),
        new InvalidDataException("Synthetic truncated history."),
        new InvalidOperationException("Synthetic failed request."),
        new ArgumentOutOfRangeException("since", "Synthetic future start."),
    ];

    [Fact]
    public async Task DeleteSeasonAsync_WhenHistoryRepeatsARowIdWithOtherValues_RefusesAsUnavailable()
    {
        var harness = new Harness();
        WithPlexShow(harness);
        harness.Tautulli.Rows = [NewRow(1, season: 2, episode: 1), NewRow(1, season: 2, episode: 2)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnavailableReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenANewRowsShowCannotBeResolved_RefusesAsUnresolved()
    {
        var harness = new Harness();

        // No metadata and no GUID: the show might be this series.
        harness.Tautulli.Rows = [NewRow(1, season: 2, episode: 1, key: 70)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenAnUnidentifiableShowHasAnotherTitle_TreatsItAsAnotherShowAndDeletes()
    {
        var harness = new Harness();

        // No metadata (the show left Plex) and a plex:// GUID with no stable ID, as the ranking bounds it by title.
        harness.Tautulli.Rows =
        [
            NewRow(1, season: 1, episode: 1, key: 70) with
            {
                Guid = "plex://episode/5d9c0000000000000000aaaa",
                GrandparentTitle = "Another Show",
            },
        ];

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(0, harness.Tautulli.ChildrenCalls);
    }

    [Theory]
    [InlineData("SYNTHETIC!")]
    [InlineData(null)]
    public async Task DeleteSeasonAsync_WhenAnUnidentifiableShowHasTheSeriesTitleOrNone_RefusesAsUnresolved(string? title)
    {
        var harness = new Harness();

        harness.Tautulli.Rows =
        [
            NewRow(1, season: 2, episode: 1, key: 70) with
            {
                GrandparentTitle = title,
            },
        ];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenAnUnidentifiableShowHasSeveralTitles_RefusesAsUnresolved()
    {
        var harness = new Harness();

        harness.Tautulli.Rows =
        [
            NewRow(1, season: 2, episode: 1, key: 70) with
            {
                GrandparentTitle = "Another Show",
            },
            NewRow(2, season: 2, episode: 1, key: 70) with
            {
                GrandparentTitle = "Synthetic",
            },
        ];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenANewRowsShowNamesThisSeriesInconsistently_RefusesAsUnresolved()
    {
        var harness = new Harness();

        harness.Tautulli.Shows[50] = new()
        {
            RatingKey = 50,
            MediaType = "show",
            Guids = ["tmdb://201", "tvdb://555"],
        };

        harness.Tautulli.Rows = [NewRow(1, season: 2, episode: 1)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenShowMetadataNamesConflictingIds_RefusesWithoutFallingBackToRowGuids()
    {
        var harness = new Harness();

        // Two TVDb IDs, one of them the series': conflicting ancestry, never resolved by a weaker source.
        harness.Tautulli.Shows[50] = new()
        {
            RatingKey = 50,
            MediaType = "show",
            Guids = ["tvdb://101", "tvdb://999"],
        };

        harness.Tautulli.Rows =
        [
            NewRow(1, season: 1, episode: 1) with
            {
                Guid = "com.plexapp.agents.thetvdb://999/1/1",
                GrandparentTitle = "Another Show",
            },
        ];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenRowGuidsNameConflictingIds_RefusesWithoutFallingBackToTheTitle()
    {
        var harness = new Harness();

        harness.Tautulli.Rows =
        [
            NewRow(1, season: 1, episode: 1, key: 70) with
            {
                Guid = "com.plexapp.agents.thetvdb://101/1/1",
                GrandparentTitle = "Another Show",
            },
            NewRow(2, season: 1, episode: 2, key: 70) with
            {
                Guid = "com.plexapp.agents.thetvdb://999/1/2",
                GrandparentTitle = "Another Show",
            },
        ];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenANewRowHasNoShowKey_RefusesAsUnresolved()
    {
        var harness = new Harness();

        harness.Tautulli.Rows =
        [
            NewRow(1, season: 2, episode: 1) with
            {
                GrandparentRatingKey = null,
            },
        ];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(2, null)]
    [InlineData(2, 9)]
    public async Task DeleteSeasonAsync_WhenANewRowOfTheSeriesCannotBeAttributedToASeason_RefusesAsUnresolved(
        int? season,
        int? episode)
    {
        var harness = new Harness();
        WithPlexShow(harness);
        harness.Tautulli.Rows = [NewRow(1, season, episode)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
        Assert.DoesNotContain(SeasonWatchRecheck.WatchedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenPlexNumberingCannotBeProven_RefusesAsUnresolvedEvenForAnotherSeason()
    {
        var harness = new Harness();
        harness.Tautulli.Shows[50] = TvTestData.Show();

        // Plex lists a season 2 episode Sonarr does not have, so the numbering does not agree.
        harness.Tautulli.AddShowChildren(50, [.. StoredEpisodes, (2, 3)]);
        harness.Tautulli.Rows = [NewRow(1, season: 2, episode: 1)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenPlexChildrenCannotBeRead_RefusesAsUnresolved()
    {
        var harness = new Harness();
        harness.Tautulli.Shows[50] = TvTestData.Show();
        harness.Tautulli.ChildrenFailure = new HttpRequestException("Synthetic children failure.");
        harness.Tautulli.Rows = [NewRow(1, season: 2, episode: 1)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
    }

    [Fact]
    public async Task DeleteSeasonAsync_ReportsTheWatchRecheckWithTheOtherSeasonReasons()
    {
        var harness = new Harness();
        harness.Tautulli.Failure = new HttpRequestException("Synthetic transport failure.");
        harness.Sonarr.Queue.Add(new(1, 7, 1, 1));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnavailableReason, exception.Reasons);
        Assert.Contains(exception.Reasons, reason => reason.StartsWith("season-download-queued:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheSeasonIsPlayingNow_RefusesWithNothingSent()
    {
        var harness = new Harness();
        WithPlexShow(harness);

        // A session in progress is not in history until it stops. Its state is not read, so a paused one counts too.
        harness.Tautulli.Activity = [LiveEpisode(season: 1, episode: 3)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.WatchedReason, exception.Reasons);
        Assert.Equal(1, harness.Tautulli.ActivityCalls);
    }

    [Fact]
    public async Task DeleteSeasonAsync_ReadsActivityBeforeHistory()
    {
        var harness = new Harness();

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(1, harness.Tautulli.ActivityCalls);
        Assert.Equal(0, harness.Tautulli.HistoryCallsBeforeLastActivity);
        Assert.Equal(1, harness.Tautulli.HistoryCalls);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenAnotherSeasonIsPlayingNow_Deletes()
    {
        var harness = new Harness();
        WithPlexShow(harness);
        harness.Tautulli.Activity = [LiveEpisode(season: 2, episode: 1)];

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.True(harness.Tautulli.ChildrenCalls > 0);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenAnotherShowIsPlayingNow_Deletes()
    {
        var harness = new Harness();
        harness.Tautulli.Shows[60] = TvTestData.Show(60, tmdbId: 999);
        harness.Tautulli.Activity = [LiveEpisode(season: 1, episode: 1, key: 60)];

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(0, harness.Tautulli.ChildrenCalls);
    }

    [Theory]
    [InlineData("movie")]
    [InlineData("track")]
    public async Task DeleteSeasonAsync_WhenOnlyOtherMediaIsPlayingNow_Deletes(string mediaType)
    {
        var harness = new Harness();

        harness.Tautulli.Activity =
        [
            new()
            {
                MediaType = mediaType,
                UserId = 1,
                RatingKey = 901,
            },
        ];

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(0, harness.Tautulli.MetadataCalls);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenActivityCannotBeRead_RefusesAsUnavailable()
    {
        var harness = new Harness();
        harness.Tautulli.ActivityFailure = new InvalidDataException("Synthetic activity failure.");

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnavailableReason, exception.Reasons);
        Assert.Equal(0, harness.Tautulli.HistoryCalls);
    }

    [Theory]
    [InlineData(null, 1, 3)]
    [InlineData(50, null, 3)]
    [InlineData(50, 1, null)]
    public async Task DeleteSeasonAsync_WhenALiveEpisodeCannotBeAttributed_RefusesAsUnresolved(
        int? key,
        int? season,
        int? episode)
    {
        var harness = new Harness();
        WithPlexShow(harness);
        harness.Tautulli.Activity = [LiveEpisode(season, episode) with { GrandparentRatingKey = key }];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(SeasonWatchRecheck.UnresolvedReason, exception.Reasons);
        Assert.DoesNotContain(SeasonWatchRecheck.WatchedReason, exception.Reasons);
    }

    /// <summary>A live episode session of Plex show <paramref name="key" />.</summary>
    private static TautulliActivitySession LiveEpisode(int? season, int? episode, int key = 50) =>
        new()
        {
            MediaType = "episode",
            UserId = 1,
            RatingKey = 9000,
            GrandparentRatingKey = key,
            ParentMediaIndex = season,
            MediaIndex = episode,
        };

    /// <summary>Every (season, episode) the harness series has with a file, as Plex lists them when numbering agrees.</summary>
    private static readonly (int Season, int Episode)[] StoredEpisodes = [(1, 1), (1, 2), (1, 3), (1, 4), (2, 1), (2, 2)];

    /// <summary>Plex show 50 is the harness series (TMDb 201) and numbers its episodes as Sonarr does.</summary>
    private static void WithPlexShow(Harness harness)
    {
        harness.Tautulli.Shows[50] = TvTestData.Show();
        harness.Tautulli.AddShowChildren(50, StoredEpisodes);
    }

    /// <summary>A play that started after the ranking's watch as-of time.</summary>
    private static TautulliEpisodeHistoryRecord NewRow(long id, int? season, int? episode, int key = 50, int user = 1) =>
        TvTestData.SeasonRow(id, season, episode, key, user) with
        {
            Date = Now
                .AddMinutes(30)
                .ToUnixTimeSeconds(),
        };

    // ---- Busy ----

    [Fact]
    public async Task DeleteSeasonAsync_WhenAWholeSeriesAttemptHoldsTheSeriesLock_IsBusyAndSendsNothing()
    {
        var harness = new Harness
        {
            Locks = new(TimeSpan.FromMilliseconds(100)),
        };

        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var seriesAttempt = harness
            .CreateAuditor()
            .ExecuteAsync(new(DeletionMediaKind.Series, 7, DeletionTrigger.SingleRow)
                {
                    TvdbId = 101,
                },
                async () =>
                {
                    holding.TrySetResult();
                    await release.Task;

                    throw new DeletionRefusedException(["synthetic: The whole-series attempt stops here."]);
                },
                () => throw new InvalidOperationException("The whole-series attempt must not delete."),
                CancellationToken.None);

        await holding.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var busy = await Assert.ThrowsAsync<DeletionTargetBusyException>(() => harness
            .CreateService()
            .DeleteSeasonAsync(Request()));

        Assert.Equal([DeletionTargetBusyException.BusyReason], busy.Reasons);
        Assert.Empty(harness.Sonarr.Calls);

        var refused = Assert.Single(harness.Audit.Entries, entry => entry.MediaKind == DeletionMediaKind.Season);
        Assert.Equal(DeletionAuditOutcome.Refused, refused.Outcome);
        Assert.False(refused.DeleteRequestSent);
        Assert.Empty(refused.Steps);
        Assert.Equal(1, refused.SeasonNumber);
        Assert.Equal([DeletionTargetBusyException.BusyReason], refused.RefusalReasons);

        release.TrySetResult();
        await Assert.ThrowsAsync<DeletionRefusedException>(() => seriesAttempt.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    // ---- Races with Sonarr (section 11.9) ----

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheSeasonHasAFileTheRankingDidNotSee_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.ImportFile(13, 5, 1300);

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("season-files-changed:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenAnOwnedFileHasAnEpisodeTheRankingDidNotSee_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.Episodes.Add(new(9, 1, 6, Now.AddYears(-1), 12));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("season-episodes-changed:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenARankedEpisodeMovedToAnotherSeason_Refuses()
    {
        var harness = new Harness();
        var moved = harness.Sonarr.Episodes.Single(episode => episode.Id == 5);
        moved.SeasonNumber = 2;
        moved.EpisodeNumber = 3;

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("season-episodes-changed:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData(5, null)]
    [InlineData(null, 1)]
    [InlineData(6, 1)]
    [InlineData(null, null)]
    public async Task DeleteSeasonAsync_WhenADownloadMayBeForTheSeason_Refuses(int? episodeId, int? seasonNumber)
    {
        var harness = new Harness();
        harness.Sonarr.Queue.Add(new(1, 7, episodeId, seasonNumber));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("season-download-queued:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(6, 2)]
    [InlineData(6, null)]
    [InlineData(null, 2)]
    public async Task DeleteSeasonAsync_WhenTheQueueHoldsOnlyAnotherSeason_Deletes(int? episodeId, int? seasonNumber)
    {
        var harness = new Harness();
        harness.Sonarr.Queue.Add(new(1, 7, episodeId, seasonNumber));

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheQueueCannotBeRead_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.QueueFailure = new HttpRequestException("Synthetic queue failure.");

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("season-queue-unavailable:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task DeleteSeasonAsync_WhenASonarrSettingChangedAfterConfirmation_Refuses(
        bool autoUnmonitor,
        bool recycleBin)
    {
        var harness = new Harness();
        harness.Sonarr.Settings = new(autoUnmonitor, recycleBin);

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("sonarr-settings-changed:", StringComparison.Ordinal));

        var entry = harness.Audit.Single();
        Assert.Equal(autoUnmonitor, entry.SonarrAutoUnmonitor);
        Assert.Equal(recycleBin, entry.RecycleBinConfigured);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheSonarrSettingsCannotBeRead_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.SettingsFailure = new HttpRequestException("Synthetic settings failure.");

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("sonarr-settings-unavailable:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenARankedFileIsAlreadyGone_DeletesOnlyTheRemainingFiles()
    {
        var harness = new Harness();
        harness.Sonarr.RemoveFile(11);

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(new SeasonFileStepCounts(2, 2, 0, 0, 0), result.Files);
        Assert.Equal([10, 12], harness.Sonarr.DeleteRequests);

        Assert.Equal([10, 12],
            harness
                .Audit
                .Single()
                .Steps
                .Where(step => step.Kind == DeletionStepKind.DeleteEpisodeFile)
                .Select(step => step.EpisodeFileId));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheSeasonOwnsNoFile_RefusesAsAlreadyClean()
    {
        var harness = new Harness();

        foreach (var fileId in SeasonOneFiles)
            harness.Sonarr.RemoveFile(fileId);

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("season-already-clean:", StringComparison.Ordinal));
    }

    // ---- Monitoring ----

    [Fact]
    public async Task DeleteSeasonAsync_Unmonitoring_UnmonitorsEveryEpisodeOfTheSeasonBeforeTheFirstDelete()
    {
        var harness = new Harness();

        await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        var calls = harness.Sonarr.Calls;
        var monitor = calls.FindIndex(call => call.StartsWith("monitor:", StringComparison.Ordinal));
        var firstDelete = calls.FindIndex(call => call.StartsWith("delete:", StringComparison.Ordinal));

        Assert.InRange(monitor, 0, firstDelete - 1);

        // Episode 5 has no file and is still unmonitored; season 2 is untouched.
        Assert.Equal("monitor:1,2,3,4,5", calls[monitor]);
        Assert.All(harness.Sonarr.Episodes.Where(episode => episode.SeasonNumber == 1), e => Assert.False(e.Monitored));
        Assert.All(harness.Sonarr.Episodes.Where(episode => episode.SeasonNumber == 2), e => Assert.True(e.Monitored));
    }

    [Fact]
    public async Task DeleteSeasonAsync_LeavingMonitoringUnchanged_SendsNoMonitorRequest()
    {
        var harness = new Harness();

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request(DeletionMonitoringChoice.LeaveUnchanged));

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Null(result.UnmonitorState);
        Assert.Empty(harness.Sonarr.MonitorRequests);
        Assert.Equal(SeasonOneFiles, harness.Sonarr.DeleteRequests);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionMonitoringChoice.LeaveUnchanged, entry.MonitoringChoice);
        Assert.All(entry.Steps, step => Assert.Equal(DeletionStepKind.DeleteEpisodeFile, step.Kind));
    }

    [Theory]
    [InlineData(true, DeletionStepState.Failed, DeletionFailureCategory.ServiceUnavailable)]
    [InlineData(false, DeletionStepState.Unknown, DeletionFailureCategory.Timeout)]
    public async Task DeleteSeasonAsync_WhenUnmonitoringFails_DeletesNothingAndIsFailed(
        bool statusError,
        DeletionStepState unmonitorState,
        DeletionFailureCategory category)
    {
        var harness = new Harness();

        harness.Sonarr.MonitorFailure = statusError
            ? new HttpRequestException("Synthetic error.", null, HttpStatusCode.Conflict)
            : new HttpRequestException("Synthetic timeout.", new TimeoutException());

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Failed, result.Outcome);
        Assert.Equal(unmonitorState, result.UnmonitorState);
        Assert.Equal(category, result.FailureCategory);
        Assert.Equal(new SeasonFileStepCounts(3, 0, 0, 0, 3), result.Files);
        Assert.Null(result.PostCheckRemainingFileCount);
        Assert.Empty(harness.Sonarr.DeleteRequests);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.False(entry.DeleteRequestSent);
        Assert.Equal(unmonitorState, entry.Steps[0].State);

        Assert.All(entry.Steps.Skip(1), step => Assert.Equal(DeletionStepState.NotAttempted, step.State));

        // Design 06 PR 6a: only the unmonitor step was sent, so a bulk action goes on.
        Assert.Equal(entry.DeleteRequestSent, SeasonBulkDeletion.FileDeleteSent(result.Files));
        Assert.False(SeasonBulkDeletion.StopsBulk(result));
    }

    // ---- Step faults (section 11.5) ----

    public enum FileDeleteFault
    {
        ServiceError,
        Timeout,
        NotFoundAlreadyGone,
        NotFoundStillListed,
    }

    public static TheoryData<int, bool, FileDeleteFault> FileFaults
    {
        get
        {
            var data = new TheoryData<int, bool, FileDeleteFault>();

            foreach (var k in new[] { 1, 2, 3 })
            foreach (var unmonitor in new[] { true, false })
            foreach (var fault in new[] { FileDeleteFault.ServiceError, FileDeleteFault.Timeout })
                data.Add(k, unmonitor, fault);

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(FileFaults))]
    public async Task DeleteSeasonAsync_AFaultOnTheKthFile_LeavesKMinusOneDeletedAndTheRestNotAttempted(
        int k,
        bool unmonitor,
        FileDeleteFault fault)
    {
        var harness = new Harness();
        harness.Sonarr.FileDeleteFaults[k] = fault;

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request(unmonitor
                ? DeletionMonitoringChoice.UnmonitorSeasonEpisodes
                : DeletionMonitoringChoice.LeaveUnchanged));

        var faultState = fault == FileDeleteFault.ServiceError
            ? DeletionStepState.Failed
            : DeletionStepState.Unknown;

        var category = fault == FileDeleteFault.ServiceError
            ? DeletionFailureCategory.ServiceUnavailable
            : DeletionFailureCategory.Timeout;

        var expectedOutcome = k == 1 && faultState == DeletionStepState.Failed
            ? DeletionAuditOutcome.Failed
            : DeletionAuditOutcome.Incomplete;

        // Exactly k-1 files deleted, and file k was sent once, never retried.
        Assert.Equal(SeasonOneFiles.Take(k - 1), harness.Sonarr.DeletedFileIds);
        Assert.Equal(SeasonOneFiles.Take(k), harness.Sonarr.DeleteRequests);

        Assert.Equal(expectedOutcome, result.Outcome);
        Assert.Equal(category, result.FailureCategory);

        var entry = harness.Audit.Single();
        Assert.Equal(expectedOutcome, entry.Outcome);
        Assert.True(entry.DeleteRequestSent);
        Assert.Equal(category, entry.FailureCategory);

        if (unmonitor)
            Assert.Equal(DeletionStepState.Succeeded, entry.Steps[0].State);

        var files = FileSteps(entry);

        for (var position = 0; position < files.Count; position++)
        {
            var expected = position < k - 1
                ? DeletionStepState.Succeeded
                : position == k - 1
                    ? faultState
                    : DeletionStepState.NotAttempted;

            Assert.Equal(expected, files[position].State);
        }

        Assert.Equal(category, files[k - 1].FailureCategory);
        Assert.Equal(3 - (k - 1), entry.PostCheckRemainingFileCount);

        // Design 06 PR 6a: a file DELETE was sent, so Incomplete and Failed both stop a bulk action.
        Assert.Equal(entry.DeleteRequestSent, SeasonBulkDeletion.FileDeleteSent(result.Files));
        Assert.True(SeasonBulkDeletion.StopsBulk(result));
    }

    [Fact]
    public async Task DeleteSeasonAsync_A404ConfirmedByAFreshRead_IsAlreadyAbsentAndTheAttemptContinues()
    {
        var harness = new Harness();
        harness.Sonarr.FileDeleteFaults[2] = FileDeleteFault.NotFoundAlreadyGone;

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(new SeasonFileStepCounts(3, 3, 0, 0, 0), result.Files);
        Assert.Equal(SeasonOneFiles, harness.Sonarr.DeleteRequests);

        var files = FileSteps(harness.Audit.Single());
        Assert.Equal(DeletionStepState.AlreadyAbsent, files[1].State);
        Assert.Null(files[1].FailureCategory);

        // The 404 is followed by a fresh episode-file read before anything else.
        var calls = harness.Sonarr.Calls;
        Assert.Equal("files", calls[calls.IndexOf("delete:11") + 1]);
    }

    [Fact]
    public async Task DeleteSeasonAsync_A404ContradictedByAFreshRead_IsFailedAndStops()
    {
        var harness = new Harness();
        harness.Sonarr.FileDeleteFaults[2] = FileDeleteFault.NotFoundStillListed;

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Incomplete, result.Outcome);
        Assert.Equal(DeletionFailureCategory.InvalidResponse, result.FailureCategory);
        Assert.Equal([10, 11], harness.Sonarr.DeleteRequests);
        Assert.Contains(harness.Sonarr.Files, file => file.Id == 11);

        var files = FileSteps(harness.Audit.Single());
        Assert.Equal(DeletionStepState.Succeeded, files[0].State);
        Assert.Equal(DeletionStepState.Failed, files[1].State);
        Assert.Equal(DeletionFailureCategory.InvalidResponse, files[1].FailureCategory);
        Assert.Equal(DeletionStepState.NotAttempted, files[2].State);
    }

    [Fact]
    public async Task DeleteSeasonAsync_AFileImportedIntoTheSeasonDuringTheAttempt_IsReportedAndNeverTouched()
    {
        var harness = new Harness();

        harness.Sonarr.AfterFileDelete = (nth, _) =>
        {
            if (nth == 1)
                harness.Sonarr.ImportFile(30, 5, 500);
        };

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(1, result.PostCheckNewFileCount);
        Assert.Equal(0, result.PostCheckRemainingFileCount);
        Assert.Equal(SeasonOneFiles, harness.Sonarr.DeleteRequests);
        Assert.Contains(harness.Sonarr.Files, file => file.Id == 30);

        var entry = harness.Audit.Single();
        Assert.Equal(1, entry.PostCheckNewFileCount);
        Assert.Equal(0, entry.PostCheckRemainingFileCount);
    }

    // ---- Step rechecks and the duration cap (section 11.3 step 13.1) ----

    public static TheoryData<string, int, bool> StepChanges
    {
        get
        {
            var data = new TheoryData<string, int, bool>();

            foreach (var change in new[] { "rule", "policy", "upgrade", "episodes" })
            foreach (var k in new[] { 1, 2 })
            foreach (var unmonitor in new[] { true, false })
                data.Add(change, k, unmonitor);

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(StepChanges))]
    public async Task DeleteSeasonAsync_AChangeBeforeAFileStep_StopsBeforeThatFilesDelete(
        string change,
        int k,
        bool unmonitor)
    {
        var harness = new Harness();
        var target = SeasonOneFiles[k - 1];

        harness.BeforeFileStep(k,
            () =>
            {
                switch (change)
                {
                    case "rule":
                        // Saved during the attempt; it would not even veto this season.
                        harness.Stores.Protections.Add(Rule(TvProtectionKind.Series, 999) with
                        {
                            UpdatedUtc = harness.Clock.Current,
                        });

                        break;
                    case "policy":
                        harness.Stores.Policy = harness.Stores.Policy with
                        {
                            PolicyVersion = harness.Stores.Policy.PolicyVersion + 1,
                        };

                        break;
                    case "upgrade":
                        harness.Sonarr.UpgradeFile(target, 40);

                        break;
                    default:
                        // An episode of another season now points at the file.
                        harness.Sonarr.Episodes.Add(new(9, 2, 3, Now.AddYears(-1), target));

                        break;
                }
            });

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request(unmonitor
                ? DeletionMonitoringChoice.UnmonitorSeasonEpisodes
                : DeletionMonitoringChoice.LeaveUnchanged));

        Assert.Equal(DeletionFailureCategory.ConditionsChanged, result.FailureCategory);
        Assert.Equal(SeasonOneFiles.Take(k - 1), harness.Sonarr.DeleteRequests);

        var entry = harness.Audit.Single();
        var files = FileSteps(entry);

        if (k == 1)
        {
            Assert.Equal(DeletionAuditOutcome.Refused, result.Outcome);
            Assert.Equal(DeletionAuditOutcome.Refused, entry.Outcome);
            Assert.False(entry.DeleteRequestSent);
            Assert.Equal([DeletionStepRefusals.ChangedDuringAttempt], entry.RefusalReasons);
            Assert.StartsWith("season-changed-during-attempt:", entry.RefusalReasons[0], StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(DeletionAuditOutcome.Incomplete, result.Outcome);
            Assert.Equal(DeletionAuditOutcome.Incomplete, entry.Outcome);
            Assert.True(entry.DeleteRequestSent);
            Assert.Equal(DeletionStepState.Succeeded, files[0].State);
        }

        Assert.Equal(DeletionFailureCategory.ConditionsChanged, entry.FailureCategory);

        Assert.All(files.Skip(k - 1),
            step =>
            {
                Assert.Equal(DeletionStepState.NotAttempted, step.State);
                Assert.Equal(DeletionFailureCategory.ConditionsChanged, step.FailureCategory);
            });

        if (unmonitor)
            Assert.Equal(DeletionStepState.Succeeded, entry.Steps[0].State);
    }

    [Fact]
    public async Task DeleteSeasonAsync_ARuleSavedAtTheInstantRevalidationBegan_StopsTheAttempt()
    {
        // A frozen clock: revalidation starts at Now, and "at or after" includes a rule saved at that instant.
        var harness = new Harness
        {
            Clock = new(Now, TimeSpan.Zero),
        };

        harness.BeforeFileStep(1,
            () => harness.Stores.Protections.Add(Rule(TvProtectionKind.Series, 999) with
            {
                UpdatedUtc = Now,
            }));

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Refused, result.Outcome);
        Assert.Equal(DeletionFailureCategory.ConditionsChanged, result.FailureCategory);
        Assert.Empty(harness.Sonarr.DeleteRequests);
        Assert.False(harness.Audit.Single().DeleteRequestSent);
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenARecheckReadFails_StopsWithItsCategoryAndSendsNoFileDelete()
    {
        var harness = new Harness();

        harness.BeforeFileStep(1,
            () => harness.Sonarr.FilesFailure = new HttpRequestException("Synthetic read failure."));

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request(DeletionMonitoringChoice.LeaveUnchanged));

        Assert.Equal(DeletionAuditOutcome.Failed, result.Outcome);
        Assert.Equal(DeletionFailureCategory.ServiceUnavailable, result.FailureCategory);
        Assert.Null(result.PostCheckRemainingFileCount);
        Assert.Empty(harness.Sonarr.Writes);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.False(entry.DeleteRequestSent);
        Assert.Empty(entry.RefusalReasons);
        Assert.All(entry.Steps, step => Assert.Equal(DeletionStepState.NotAttempted, step.State));

        // Design 06 PR 6a: Failed with no file DELETE sent does not stop a bulk action.
        Assert.Equal(entry.DeleteRequestSent, SeasonBulkDeletion.FileDeleteSent(result.Files));
        Assert.False(SeasonBulkDeletion.StopsBulk(result));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheDurationCapPassesBeforeTheFirstStep_SendsNothingAndIsRefused()
    {
        var harness = new Harness();
        harness.BeforeFileStep(1, () => harness.Clock.Advance(TimeSpan.FromMinutes(11)));

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Refused, result.Outcome);
        Assert.Equal(DeletionFailureCategory.TimeLimitReached, result.FailureCategory);
        Assert.Empty(harness.Sonarr.Writes);

        var entry = harness.Audit.Single();
        Assert.False(entry.DeleteRequestSent);
        Assert.Equal([DeletionStepRefusals.TimeLimit], entry.RefusalReasons);
        Assert.All(entry.Steps, step => Assert.Equal(DeletionStepState.NotAttempted, step.State));
    }

    [Fact]
    public async Task DeleteSeasonAsync_WhenTheDurationCapPassesDuringTheAttempt_SendsNothingMore()
    {
        var harness = new Harness();
        harness.BeforeFileStep(2, () => harness.Clock.Advance(TimeSpan.FromMinutes(11)));

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Incomplete, result.Outcome);
        Assert.Equal(DeletionFailureCategory.TimeLimitReached, result.FailureCategory);
        Assert.Equal([10], harness.Sonarr.DeleteRequests);

        var files = FileSteps(harness.Audit.Single());
        Assert.Equal(DeletionStepState.Succeeded, files[0].State);
        Assert.All(files.Skip(1), step => Assert.Equal(DeletionStepState.NotAttempted, step.State));
    }

    // ---- Retry and latest attempts (section 11.6) ----

    [Fact]
    public async Task DeleteSeasonAsync_ARetryAfterAnIncompleteAttempt_DeletesOnlyTheRemainingFiles()
    {
        var harness = new Harness();
        harness.Sonarr.FileDeleteFaults[2] = FileDeleteFault.ServiceError;

        var first = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Incomplete, first.Outcome);
        Assert.Equal([10], harness.Sonarr.DeletedFileIds);

        var latest = await harness
            .CreateService()
            .GetLatestAttemptsAsync();

        var summary = Assert.Single(latest);
        Assert.Equal(new SeasonAttemptKey(7, 1), summary.Key);
        Assert.Equal(first.AuditId, summary.Value.AuditId);
        Assert.Equal(DeletionAuditOutcome.Incomplete, summary.Value.Outcome);
        Assert.True(summary.Value.OffersRetry);
        Assert.Equal(new SeasonFileStepCounts(3, 1, 0, 1, 1), summary.Value.Files);

        var preflight = await harness
            .CreateService()
            .GetDeletionPreflightAsync(7, 1);

        Assert.Equal(2, preflight.CurrentFileCount);
        Assert.Equal(3, preflight.RankedFileCount);
        Assert.True(preflight.DiffersFromRanking);
        Assert.Equal(first.AuditId, preflight.LatestAttempt?.AuditId);
        Assert.True(preflight.LatestAttempt?.OffersRetry);

        harness.Sonarr.FileDeleteFaults.Clear();
        var requestsBefore = harness.Sonarr.DeleteRequests.Count;

        var retry = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, retry.Outcome);
        Assert.Equal(new SeasonFileStepCounts(2, 2, 0, 0, 0), retry.Files);
        Assert.Equal([11, 12], harness.Sonarr.DeleteRequests.Skip(requestsBefore));
        Assert.Equal(SeasonOneFiles, harness.Sonarr.DeletedFileIds);

        var after = Assert.Single(await harness
            .CreateService()
            .GetLatestAttemptsAsync());

        Assert.Equal(retry.AuditId, after.Value.AuditId);
        Assert.False(after.Value.OffersRetry);

        // The earlier entry is never resolved by the retry.
        Assert.Equal(DeletionAuditOutcome.Incomplete,
            harness.Audit.Entries.Single(entry => entry.Id == first.AuditId).Outcome);
    }

    [Fact]
    public async Task GetLatestAttemptsAsync_KeysEachSeasonSeparatelyAndReadsOnlyTheAuditTrail()
    {
        var harness = new Harness();

        await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        harness.SetRanking(harness.RankedSeries, harness.RankedSeasonRow(2));

        await harness
            .CreateService()
            .DeleteSeasonAsync(Request() with
            {
                SeasonNumber = 2,
                ConfirmedFileIds = [20, 21],
            });

        var callsBefore = harness.Sonarr.Calls.Count;

        var latest = await harness
            .CreateService()
            .GetLatestAttemptsAsync();

        Assert.Equal([new SeasonAttemptKey(7, 1), new SeasonAttemptKey(7, 2)], latest.Keys.OrderBy(key => key.SeasonNumber));
        Assert.All(latest.Values, summary => Assert.Equal(DeletionAuditOutcome.Deleted, summary.Outcome));
        Assert.Equal(callsBefore, harness.Sonarr.Calls.Count);
    }

    // ---- Preflight ----

    [Fact]
    public async Task GetDeletionPreflightAsync_ReportsCurrentAndRankedFilesAndSettings_AndSendsNothing()
    {
        var harness = new Harness();
        harness.Sonarr.RemoveFile(11);

        var preflight = await harness
            .CreateService()
            .GetDeletionPreflightAsync(7, 1);

        Assert.Equal(7, preflight.SonarrId);
        Assert.Equal(101, preflight.SeriesTvdbId);
        Assert.Equal(201, preflight.SeriesTmdbId);
        Assert.Equal(1, preflight.SeasonNumber);
        Assert.Equal("Synthetic", preflight.SeriesTitle);
        Assert.Equal(2, preflight.CurrentFileCount);
        Assert.Equal(2200, preflight.CurrentBytes);
        Assert.Equal(3, preflight.RankedFileCount);
        Assert.Equal(3300, preflight.RankedBytes);
        Assert.True(preflight.DiffersFromRanking);
        Assert.True(preflight.RecycleBinConfigured);
        Assert.False(preflight.SonarrAutoUnmonitor);
        Assert.Null(preflight.LatestAttempt);

        Assert.Empty(harness.Sonarr.Writes);
        Assert.Empty(harness.Audit.Entries);
    }

    [Fact]
    public async Task GetDeletionPreflightAsync_WhenTheSettingsCannotBeRead_ThrowsAFixedReason()
    {
        var harness = new Harness();
        harness.Sonarr.SettingsFailure = new HttpRequestException("http://sonarr.invalid/?apikey=secret");

        var exception = await Assert.ThrowsAsync<SeasonDeletionPreflightException>(() => harness
            .CreateService()
            .GetDeletionPreflightAsync(7, 1));

        Assert.DoesNotContain("sonarr.invalid", exception.Message, StringComparison.Ordinal);
        Assert.Empty(harness.Sonarr.Writes);
    }

    [Fact]
    public async Task GetDeletionPreflightAsync_WhenTheSeasonIsNotRanked_Throws()
    {
        var harness = new Harness();
        harness.SetRanking(harness.RankedSeries, harness.RankedSeasonRow(2));

        await Assert.ThrowsAsync<SeasonDeletionPreflightException>(() => harness
            .CreateService()
            .GetDeletionPreflightAsync(7, 1));

        Assert.Empty(harness.Sonarr.Writes);
    }

    // ---- Helpers ----

    private static SeasonDeletionRequest Request(
        DeletionMonitoringChoice monitoring = DeletionMonitoringChoice.UnmonitorSeasonEpisodes) =>
        new(7, 101, 201, 1, DeletionTrigger.SingleRow, monitoring, true, false, [10, 11, 12]);

    private static async Task<DeletionRefusedException> AssertRefusedAsync(
        Harness harness,
        SeasonDeletionRequest? request = null)
    {
        var actual = request ?? Request();

        var exception = await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateService()
            .DeleteSeasonAsync(actual));

        Assert.NotEmpty(exception.Reasons);
        AssertNothingSent(harness, actual, DeletionAuditOutcome.Refused);
        Assert.Equal(exception.Reasons, harness.Audit.Single().RefusalReasons);

        return exception;
    }

    private static async Task AssertIdentityChangedAsync(Harness harness, SeasonDeletionRequest? request = null)
    {
        var actual = request ?? Request();

        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteSeasonAsync(actual));

        AssertNothingSent(harness, actual, DeletionAuditOutcome.IdentityChanged);
    }

    private static void AssertNothingSent(Harness harness, SeasonDeletionRequest request, DeletionAuditOutcome outcome)
    {
        Assert.Empty(harness.Sonarr.Writes);

        var entry = harness.Audit.Single();
        Assert.Equal(outcome, entry.Outcome);
        Assert.Equal(DeletionMediaKind.Season, entry.MediaKind);
        Assert.Equal(request.SeasonNumber, entry.SeasonNumber);
        Assert.False(entry.DeleteRequestSent);
        Assert.Empty(entry.Steps);
    }

    private static void AssertFileStep(DeletionAuditStep step, int fileId, long size, DeletionStepState state)
    {
        Assert.Equal(DeletionStepKind.DeleteEpisodeFile, step.Kind);
        Assert.Equal(fileId, step.EpisodeFileId);
        Assert.Equal(size, step.SizeBytes);
        Assert.Null(step.EpisodeCount);
        Assert.Equal(state, step.State);
    }

    private static List<DeletionAuditStep> FileSteps(DeletionAuditEntry entry) =>
        entry
            .Steps
            .Where(step => step.Kind == DeletionStepKind.DeleteEpisodeFile)
            .OrderBy(step => step.Position)
            .ToList();

    private static TvProtectionRule Rule(
        TvProtectionKind kind,
        int externalId,
        int? seasonNumber = null,
        TvCreditRole? role = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            ExternalId = externalId,
            Role = role,
            SeasonNumber = seasonNumber,
            DisplayLabel = "Synthetic rule",
            IsActive = true,
        };

    private static SonarrSeries Series(
        int? tvdbId = 101,
        string status = "ended",
        IReadOnlyList<int>? tags = null) =>
        new()
        {
            Id = 7,
            Title = "Synthetic",
            Status = status,
            SeriesType = "standard",
            TvdbId = tvdbId,
            TmdbId = 201,
            Added = Now.AddYears(-2),
            Tags = tags ?? [],
        };

    /// <summary>A clock that moves forward by <paramref name="tick" /> on every read, shared by service and auditor.</summary>
    private sealed class TickingClock(DateTimeOffset start, TimeSpan tick) : IClock
    {
        private readonly Lock _gate = new();
        private DateTimeOffset _now = start;

        /// <summary>The next reading, without advancing.</summary>
        public DateTimeOffset Current
        {
            get
            {
                lock (_gate)
                    return _now;
            }
        }

        public DateTimeOffset UtcNow
        {
            get
            {
                lock (_gate)
                {
                    var now = _now;
                    _now += tick;

                    return now;
                }
            }
        }

        public void Advance(TimeSpan by)
        {
            lock (_gate)
                _now += by;
        }
    }

    private sealed class EpisodeState(int id, int seasonNumber, int episodeNumber, DateTimeOffset? airDateUtc, int? fileId)
    {
        public int Id { get; } = id;

        public int SeasonNumber { get; set; } = seasonNumber;

        public int EpisodeNumber { get; set; } = episodeNumber;

        public DateTimeOffset? AirDateUtc { get; set; } = airDateUtc;

        public int? FileId { get; set; } = fileId;

        public bool Monitored { get; set; } = true;
    }

    private sealed class FileState(int id, long size, DateTimeOffset? dateAdded, int? seasonNumber)
    {
        public int Id { get; } = id;

        public long Size { get; } = size;

        public DateTimeOffset? DateAdded { get; set; } = dateAdded;

        public int? SeasonNumber { get; } = seasonNumber;
    }

    /// <summary>
    ///     A stateful Sonarr for series 7. A successful file DELETE removes the file and clears it from its episodes, so
    ///     later reads reflect it. Every call is logged in order.
    /// </summary>
    private sealed class SeasonSonarrClient : ISonarrClient
    {
        private int _fileDeletes;

        public IReadOnlyList<SonarrSeries> Series { get; set; } = [];

        public List<EpisodeState> Episodes { get; } = [];

        public List<FileState> Files { get; } = [];

        public List<SonarrQueueItem> Queue { get; } = [];

        public SonarrMediaManagementSettings Settings { get; set; } = new(false, true);

        public Exception? SettingsFailure { get; set; }

        public Exception? QueueFailure { get; set; }

        public Exception? MonitorFailure { get; set; }

        /// <summary>When set, every episode-file read fails with it.</summary>
        public Exception? FilesFailure { get; set; }

        /// <summary>A fault for the nth file DELETE (1-based).</summary>
        public Dictionary<int, FileDeleteFault> FileDeleteFaults { get; } = [];

        /// <summary>Runs after the nth file DELETE (1-based) answered without throwing.</summary>
        public Action<int, int>? AfterFileDelete { get; set; }

        public List<string> Calls { get; } = [];

        public List<int> DeleteRequests { get; } = [];

        public List<int> DeletedFileIds { get; } = [];

        public List<IReadOnlyList<int>> MonitorRequests { get; } = [];

        public IReadOnlyList<string> Writes =>
            Calls
                .Where(call => call.StartsWith("monitor:", StringComparison.Ordinal) ||
                               call.StartsWith("delete:", StringComparison.Ordinal))
                .ToList();

        public void RemoveFile(int fileId)
        {
            Files.RemoveAll(file => file.Id == fileId);

            foreach (var episode in Episodes.Where(episode => episode.FileId == fileId))
                episode.FileId = null;
        }

        public void ImportFile(int fileId, int episodeId, long size)
        {
            var episode = Episodes.Single(e => e.Id == episodeId);
            Files.Add(new(fileId, size, Now.AddYears(-1), episode.SeasonNumber));
            episode.FileId = fileId;
        }

        /// <summary>Replaces a file with a new ID, as an upgrade does, keeping its episodes.</summary>
        public void UpgradeFile(int fileId, int newFileId)
        {
            var file = Files.Single(f => f.Id == fileId);
            Files.Remove(file);
            Files.Add(new(newFileId, file.Size + 1, Now.AddYears(-1), file.SeasonNumber));

            foreach (var episode in Episodes.Where(episode => episode.FileId == fileId))
                episode.FileId = newFileId;
        }

        public Task<IReadOnlyList<SonarrSeries>> GetSeriesAsync(CancellationToken cancellationToken = default)
        {
            Calls.Add("series");

            return Task.FromResult(Series);
        }

        public Task<IReadOnlyList<SonarrEpisode>> GetEpisodesAsync(
            int seriesId,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("episodes");

            return Task.FromResult<IReadOnlyList<SonarrEpisode>>(Episodes
                .Select(episode => new SonarrEpisode
                {
                    Id = episode.Id,
                    SeriesId = 7,
                    SeasonNumber = episode.SeasonNumber,
                    EpisodeNumber = episode.EpisodeNumber,
                    AirDateUtc = episode.AirDateUtc,
                    EpisodeFileId = episode.FileId,
                    HasFile = episode.FileId is not null,
                    Monitored = episode.Monitored,
                })
                .ToList());
        }

        public Task<IReadOnlyList<SonarrEpisodeFile>> GetEpisodeFilesAsync(
            int seriesId,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("files");

            if (FilesFailure is not null)
                return Task.FromException<IReadOnlyList<SonarrEpisodeFile>>(FilesFailure);

            return Task.FromResult<IReadOnlyList<SonarrEpisodeFile>>(Files
                .Select(file => new SonarrEpisodeFile
                {
                    Id = file.Id,
                    SeriesId = 7,
                    Size = file.Size,
                    DateAdded = file.DateAdded,
                    SeasonNumber = file.SeasonNumber,
                })
                .ToList());
        }

        public Task<SonarrMediaManagementSettings> GetMediaManagementSettingsAsync(
            CancellationToken cancellationToken = default)
        {
            Calls.Add("settings");

            return SettingsFailure is null
                ? Task.FromResult(Settings)
                : Task.FromException<SonarrMediaManagementSettings>(SettingsFailure);
        }

        public Task<IReadOnlyList<SonarrQueueItem>> GetQueueForSeriesAsync(
            int seriesId,
            CancellationToken cancellationToken = default)
        {
            Calls.Add("queue");

            return QueueFailure is null
                ? Task.FromResult<IReadOnlyList<SonarrQueueItem>>(Queue
                    .Where(item => item.SeriesId == seriesId)
                    .ToList())
                : Task.FromException<IReadOnlyList<SonarrQueueItem>>(QueueFailure);
        }

        public Task DeleteSeriesAsync(int seriesId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("A season attempt must never delete the series.");

        public Task<SonarrEpisodeFileDeleteResult> DeleteEpisodeFileAsync(
            int episodeFileId,
            CancellationToken cancellationToken = default)
        {
            var nth = ++_fileDeletes;
            Calls.Add($"delete:{episodeFileId}");
            DeleteRequests.Add(episodeFileId);

            SonarrEpisodeFileDeleteResult result;

            switch (FileDeleteFaults.GetValueOrDefault(nth, (FileDeleteFault)(-1)))
            {
                case FileDeleteFault.ServiceError:
                    return Task.FromException<SonarrEpisodeFileDeleteResult>(
                        new HttpRequestException("Synthetic error.", null, HttpStatusCode.InternalServerError));
                case FileDeleteFault.Timeout:
                    return Task.FromException<SonarrEpisodeFileDeleteResult>(
                        new HttpRequestException("Synthetic timeout.", new TimeoutException()));
                case FileDeleteFault.NotFoundAlreadyGone:
                    RemoveFile(episodeFileId);
                    result = SonarrEpisodeFileDeleteResult.NotFound;

                    break;
                case FileDeleteFault.NotFoundStillListed:
                    result = SonarrEpisodeFileDeleteResult.NotFound;

                    break;
                default:
                    if (Files.Any(file => file.Id == episodeFileId))
                    {
                        RemoveFile(episodeFileId);
                        DeletedFileIds.Add(episodeFileId);
                        result = SonarrEpisodeFileDeleteResult.Deleted;
                    }
                    else
                    {
                        result = SonarrEpisodeFileDeleteResult.NotFound;
                    }

                    break;
            }

            AfterFileDelete?.Invoke(nth, episodeFileId);

            return Task.FromResult(result);
        }

        public Task SetEpisodesMonitoredAsync(
            IReadOnlyList<int> episodeIds,
            bool monitored,
            CancellationToken cancellationToken = default)
        {
            Calls.Add($"monitor:{string.Join(",", episodeIds)}");
            MonitorRequests.Add(episodeIds.ToArray());

            if (MonitorFailure is not null)
                return Task.FromException(MonitorFailure);

            foreach (var episode in Episodes.Where(episode => episodeIds.Contains(episode.Id)))
                episode.Monitored = monitored;

            return Task.CompletedTask;
        }

        public Task<SonarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Harness
    {
        public Harness()
        {
            Sonarr.Series = [SonarrSeasonManagementServiceTests.Series()];

            Sonarr.Episodes.AddRange(
            [
                new(1, 1, 1, Now.AddYears(-1), 10),
                new(2, 1, 2, Now.AddYears(-1), 11),
                new(3, 1, 3, Now.AddYears(-1), 12),
                new(4, 1, 4, Now.AddYears(-1), 12),
                new(5, 1, 5, Now.AddYears(-1), null),
                new(6, 2, 1, Now.AddYears(-1), 20),
                new(7, 2, 2, Now.AddYears(-1), 21),
            ]);

            Sonarr.Files.AddRange(
            [
                new(10, 1000, Now.AddYears(-1), 1),
                new(11, 1100, Now.AddYears(-1), 1),
                new(12, 1200, Now.AddYears(-1), 1),
                new(20, 2000, Now.AddYears(-1), 2),
                new(21, 2100, Now.AddYears(-1), 2),
            ]);

            Stores.Policy = new()
            {
                Season = new()
                {
                    EnableSeasonCandidates = true,
                },
            };

            SetRanking(RankedSeries, RankedSeasonRow(1), RankedSeasonRow(2));
        }

        public TickingClock Clock { get; init; } = new(Now, TimeSpan.FromMilliseconds(10));

        public SeasonSonarrClient Sonarr { get; } = new();

        public TvTmdbClient Tmdb { get; } = new();

        public TvMemoryStores Stores { get; } = new();

        public MemoryDeletionAuditStore Audit { get; } = new();

        public FakeSeerrRequestHistoryProvider Seerr { get; } = new();

        public DeletionTargetLocks Locks { get; init; } = new();

        public LiveDeletionAttempts Live { get; } = new();

        /// <summary>Tautulli for the watch recheck: no history unless a test adds rows.</summary>
        public TvTautulliClient Tautulli { get; } = new();

        public Guid RunId { get; private set; }

        /// <summary>The series row of the latest completed TV ranking, with fresh zero-play watch data.</summary>
        public TvRankingItem RankedSeries { get; } = TvTestData.Item() with
        {
            SonarrId = 7,
        };

        /// <summary>Adds a new completed TV run holding these rows; it becomes the latest.</summary>
        public void SetRanking(TvRankingItem? series, params TvSeasonRankingItem[] seasons)
        {
            var runId = RunId = Guid.NewGuid();

            Stores.Runs.Add(new()
            {
                RunId = runId,
                StartedUtc = Now.AddHours(-1),
                Status = RankingRunStatus.Completed,
                PolicyVersion = 1,
                Failures = [],
            });

            Stores.Snapshots[runId] = series is null
                ? []
                : [series];

            Stores.Seasons[runId] = seasons;
        }

        /// <summary>A season row as a ranking of Sonarr's current state would store it, with fresh zero-play watch.</summary>
        public TvSeasonRankingItem RankedSeasonRow(int seasonNumber)
        {
            var episodes = Sonarr
                .Episodes
                .Where(episode => episode.SeasonNumber == seasonNumber)
                .OrderBy(episode => episode.Id)
                .ToList();

            var files = Sonarr
                .Files
                .Where(file => Sonarr
                                   .Episodes
                                   .Where(episode => episode.FileId == file.Id)
                                   .Select(episode => episode.SeasonNumber)
                                   .Distinct()
                                   .ToList() is [var only] &&
                               only == seasonNumber)
                .OrderBy(file => file.Id)
                .Select(file => new TvSeasonFile(file.Id, file.Size))
                .ToList();

            return new()
            {
                SonarrId = 7,
                SeriesTvdbId = 101,
                SeasonNumber = seasonNumber,
                StoredFileCount = files.Count,
                StoredEpisodeCount = episodes.Count(episode => episode.FileId is not null),
                StoredBytes = files.Sum(file => file.SizeBytes),
                EpisodePlays = 0,
                DistinctViewers = 0,
                WatchWindowStartUtc = Now.AddDays(-365),
                PolicyVersion = 1,
                EvaluatedUtc = Now.AddHours(-1),
                IsEligible = true,
                TotalScore = 0.625 + seasonNumber,
                Contributions =
                [
                    new("tv-season-storage-impact", "Season storage impact", 0.5, 1, 0.5, "Synthetic."),
                    new("tv-season-watch-recency", "Season watch recency", 0.125, 1, 0.125, "Synthetic."),
                ],
                Files = files,
                Episodes = episodes
                    .Select(episode => new TvSeasonEpisode(episode.Id, episode.FileId))
                    .ToList(),
            };
        }

        /// <summary>
        ///     Runs <paramref name="change" /> after revalidation and before the kth file step's recheck: at the
        ///     write-ahead for the first file, otherwise after the previous file's DELETE.
        /// </summary>
        public void BeforeFileStep(int k, Action change)
        {
            if (k == 1)
                Audit.AddWithStepsFailure = _ =>
                {
                    change();

                    return null;
                };
            else
                Sonarr.AfterFileDelete = (nth, _) =>
                {
                    if (nth == k - 1)
                        change();
                };
        }

        public DeletionAuditor CreateAuditor() =>
            new(Audit, new AllowingDeletionSessionGate(), Locks, Live, Clock, NullLogger<DeletionAuditor>.Instance);

        public SonarrSeasonManagementService CreateService() =>
            new(Sonarr,
                new SonarrInventoryProvider(Sonarr),
                new TvMetadataProvider(Tmdb, Stores),
                Stores,
                Stores,
                Stores,
                Seerr,
                Audit,
                Clock,
                CreateAuditor(),
                Tautulli);

        public SonarrSeriesManagementService CreateSeriesService() =>
            new(Sonarr,
                new SonarrInventoryProvider(Sonarr),
                new TvMetadataProvider(Tmdb, Stores),
                Stores,
                Stores,
                Stores,
                Seerr,
                Clock,
                CreateAuditor(),
                new UnconfiguredSeerrClient());
    }
}
