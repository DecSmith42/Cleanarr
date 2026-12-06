using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Tests.Television;
using Cleanarr.Domain.Time;
using Cleanarr.Radarr;
using Cleanarr.Sonarr;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>
///     The admin review flow: which attempts are unresolved (stuck, never merely in flight), recording a review, and
///     the advisory Radarr and Sonarr hints.
/// </summary>
public sealed class DeletionReviewServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly LiveDeletionAttempts _live = new();
    private readonly RadarrMoviesClient _radarr = new();
    private readonly TvSonarrClient _sonarr = new();
    private readonly MemoryDeletionAuditStore _store = new();

    [Fact]
    public async Task GetUnresolvedAsync_ExcludesALivePendingEntryUntilItsRegistrationEnds()
    {
        var pending = Movie(DeletionAuditOutcome.Pending, true);
        await _store.AddAsync(pending);

        var registration = _live.Register(pending.Id);

        Assert.Empty(await Service().GetUnresolvedAsync());

        await Assert.ThrowsAsync<DeletionReviewRejectedException>(() =>
            Service().ReviewAsync(pending.Id, DeletionAuditResolution.ConfirmedDeleted));

        Assert.Empty(_store.Reviews);

        registration.Dispose();

        // Returned at once, with no age threshold: the entry was written a moment ago.
        Assert.Equal([pending.Id], (await Service().GetUnresolvedAsync()).Select(entry => entry.Id));

        await Service().ReviewAsync(pending.Id, DeletionAuditResolution.ConfirmedDeleted);

        Assert.Equal(new DeletionAuditReview(pending.Id, DeletionAuditResolution.ConfirmedDeleted, Now),
            Assert.Single(_store.Reviews));

        Assert.Empty(await Service().GetUnresolvedAsync());
    }

    [Fact]
    public async Task GetUnresolvedAsync_ReturnsAFailedSentEntryEvenWhenItsIdIsLive()
    {
        var failed = Movie(DeletionAuditOutcome.Failed, true);
        await _store.AddAsync(failed);

        using var registration = _live.Register(failed.Id);

        Assert.Equal([failed.Id], (await Service().GetUnresolvedAsync()).Select(entry => entry.Id));
    }

    [Fact]
    public async Task GetUnresolvedAsync_ExcludesResolvedEntries()
    {
        await _store.AddAsync(Movie(DeletionAuditOutcome.Failed, false));
        await _store.AddAsync(Movie(DeletionAuditOutcome.Deleted, true));
        await _store.AddAsync(Movie(DeletionAuditOutcome.Refused, false));
        await _store.AddAsync(Movie(DeletionAuditOutcome.IdentityChanged, false));

        Assert.Empty(await Service().GetUnresolvedAsync());
    }

    [Fact]
    public async Task GetUnresolvedAsync_MapsEachLibraryToItsMediaKind()
    {
        var movie = Movie(DeletionAuditOutcome.Pending, true);
        var series = Series(DeletionAuditOutcome.Failed, true);
        await _store.AddAsync(movie);
        await _store.AddAsync(series);

        Assert.Equal([movie.Id], (await Service().GetUnresolvedAsync(AutomationLibrary.Movies)).Select(e => e.Id));

        Assert.Equal([series.Id],
            (await Service().GetUnresolvedAsync(AutomationLibrary.Television)).Select(e => e.Id));

        Assert.Equal([movie.Id, series.Id], (await Service().GetUnresolvedAsync()).Select(e => e.Id));
    }

    [Fact]
    public async Task GetUnresolvedAsync_UndefinedLibrary_Throws() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Service().GetUnresolvedAsync((AutomationLibrary)99));

    [Fact]
    public async Task ReviewAsync_UndefinedResolution_ThrowsAndRecordsNothing()
    {
        var pending = Movie(DeletionAuditOutcome.Pending, true);
        await _store.AddAsync(pending);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Service().ReviewAsync(pending.Id, (DeletionAuditResolution)99));

        Assert.Empty(_store.Reviews);
    }

    [Fact]
    public async Task ReviewAsync_ResolvedOrAlreadyReviewedEntry_IsRejectedByTheStore()
    {
        var deleted = Movie(DeletionAuditOutcome.Deleted, true);
        var pending = Movie(DeletionAuditOutcome.Pending, true);
        await _store.AddAsync(deleted);
        await _store.AddAsync(pending);

        await Assert.ThrowsAsync<DeletionReviewRejectedException>(() =>
            Service().ReviewAsync(deleted.Id, DeletionAuditResolution.ConfirmedDeleted));

        await Service().ReviewAsync(pending.Id, DeletionAuditResolution.ConfirmedPartial);

        await Assert.ThrowsAsync<DeletionReviewRejectedException>(() =>
            Service().ReviewAsync(pending.Id, DeletionAuditResolution.ConfirmedDeleted));

        Assert.Equal(DeletionAuditResolution.ConfirmedPartial, Assert.Single(_store.Reviews).Resolution);
    }

    [Fact]
    public async Task ThroughTheAuditor_AnAttemptWhoseOutcomeWriteFails_IsUnresolvedAsSoonAsItEnds()
    {
        _store.CompleteFailure = new InvalidOperationException("Synthetic outcome write failure.");

        await Auditor()
            .ExecuteAsync(new(DeletionMediaKind.Movie, 42, DeletionTrigger.SingleRow)
                {
                    TmdbId = 603,
                },
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                CancellationToken.None);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Pending, entry.Outcome);
        Assert.Empty(_live.Snapshot());

        Assert.Equal([entry.Id], (await Service().GetUnresolvedAsync()).Select(e => e.Id));

        await Service().ReviewAsync(entry.Id, DeletionAuditResolution.ConfirmedNotDeleted);

        Assert.Equal(new DeletionAuditReview(entry.Id, DeletionAuditResolution.ConfirmedNotDeleted, Now),
            Assert.Single(_store.Reviews));
    }

    [Fact]
    public async Task ThroughTheAuditor_AnAttemptInFlight_IsNeverUnresolved()
    {
        // The outcome write fails too, so the entry is unresolved once the attempt has ended.
        _store.CompleteFailure = new InvalidOperationException("Synthetic outcome write failure.");

        IReadOnlyList<DeletionAuditEntry>? unresolvedDuringDelete = null;
        Exception? reviewDuringDelete = null;
        var pendingDuringDelete = false;

        await Auditor()
            .ExecuteAsync(new(DeletionMediaKind.Movie, 42, DeletionTrigger.SingleRow)
                {
                    TmdbId = 603,
                },
                () => Task.CompletedTask,
                async () =>
                {
                    var entry = _store.Single();
                    pendingDuringDelete = entry.Outcome == DeletionAuditOutcome.Pending;
                    unresolvedDuringDelete = await Service().GetUnresolvedAsync();

                    reviewDuringDelete = await Record.ExceptionAsync(() =>
                        Service().ReviewAsync(entry.Id, DeletionAuditResolution.ConfirmedDeleted));
                },
                CancellationToken.None);

        Assert.True(pendingDuringDelete);
        Assert.NotNull(unresolvedDuringDelete);
        Assert.Empty(unresolvedDuringDelete);
        Assert.IsType<DeletionReviewRejectedException>(reviewDuringDelete);
        Assert.Empty(_store.Reviews);

        Assert.Equal([_store.Single().Id], (await Service().GetUnresolvedAsync()).Select(e => e.Id));
    }

    [Fact]
    public async Task GetHintsAsync_ComparesEachMovieWithRadarrsRecord()
    {
        _radarr.Movies = [RadarrMovie(42, 603), RadarrMovie(44, 999)];

        var present = Movie(DeletionAuditOutcome.Pending, true);

        var notFound = Movie(DeletionAuditOutcome.Pending, true) with
        {
            ManagerId = 43,
        };

        var changed = Movie(DeletionAuditOutcome.Failed, true) with
        {
            ManagerId = 44,
            TmdbId = 700,
        };

        var hints = await Service().GetHintsAsync([present, notFound, changed]);

        Assert.Equal(DeletionReviewHint.RecordPresent, hints[present.Id]);
        Assert.Equal(DeletionReviewHint.RecordNotFound, hints[notFound.Id]);
        Assert.Equal(DeletionReviewHint.RecordChanged, hints[changed.Id]);
        Assert.Equal(3, hints.Count);

        // One catalog read for every movie entry, and none of Sonarr.
        Assert.Equal(1, _radarr.GetMoviesCalls);
        Assert.Equal(0, _sonarr.GetSeriesCalls);
    }

    [Fact]
    public async Task GetHintsAsync_MovieWithoutTmdbIdOrWithADuplicatedRecord_CouldNotCheck()
    {
        _radarr.Movies = [RadarrMovie(42, 603), RadarrMovie(45, 1), RadarrMovie(45, 2)];

        var noTmdb = Movie(DeletionAuditOutcome.Pending, true) with
        {
            TmdbId = null,
        };

        var duplicated = Movie(DeletionAuditOutcome.Pending, true) with
        {
            ManagerId = 45,
            TmdbId = 1,
        };

        var hints = await Service().GetHintsAsync([noTmdb, duplicated]);

        Assert.Equal(DeletionReviewHint.CouldNotCheck, hints[noTmdb.Id]);
        Assert.Equal(DeletionReviewHint.CouldNotCheck, hints[duplicated.Id]);
    }

    [Fact]
    public async Task GetHintsAsync_ComparesEachSeriesWithSonarrsRecordOnTvdbAndTmdb()
    {
        _sonarr.Series = [SonarrSeries(7, 101, 201), SonarrSeries(9, 103, null)];

        var both = Series(DeletionAuditOutcome.Pending, true);

        var tvdbOnly = Series(DeletionAuditOutcome.Pending, true) with
        {
            TmdbId = null,
        };

        var tmdbOnly = Series(DeletionAuditOutcome.Pending, true) with
        {
            TvdbId = null,
        };

        var otherTvdb = Series(DeletionAuditOutcome.Pending, true) with
        {
            TvdbId = 102,
        };

        var otherTmdb = Series(DeletionAuditOutcome.Pending, true) with
        {
            TmdbId = 202,
        };

        var tmdbMissingInSonarr = Series(DeletionAuditOutcome.Pending, true) with
        {
            ManagerId = 9,
            TvdbId = 103,
            TmdbId = 203,
        };

        // Sonarr no longer reports the TMDb ID the audit recorded, and has no TVDb ID to compare against it.
        var nothingToCompare = Series(DeletionAuditOutcome.Pending, true) with
        {
            ManagerId = 9,
            TvdbId = null,
            TmdbId = 203,
        };

        var notFound = Series(DeletionAuditOutcome.Pending, true) with
        {
            ManagerId = 8,
        };

        var noIdentity = Series(DeletionAuditOutcome.Pending, true) with
        {
            TvdbId = null,
            TmdbId = null,
        };

        var hints = await Service()
            .GetHintsAsync([both, tvdbOnly, tmdbOnly, otherTvdb, otherTmdb, tmdbMissingInSonarr, nothingToCompare, notFound,
                noIdentity]);

        Assert.Equal(DeletionReviewHint.RecordPresent, hints[both.Id]);
        Assert.Equal(DeletionReviewHint.RecordPresent, hints[tvdbOnly.Id]);
        Assert.Equal(DeletionReviewHint.RecordPresent, hints[tmdbOnly.Id]);
        Assert.Equal(DeletionReviewHint.RecordChanged, hints[otherTvdb.Id]);
        Assert.Equal(DeletionReviewHint.RecordChanged, hints[otherTmdb.Id]);
        // A missing ID in Sonarr is no evidence of other media; the TVDb ID still matches.
        Assert.Equal(DeletionReviewHint.RecordPresent, hints[tmdbMissingInSonarr.Id]);
        Assert.Equal(DeletionReviewHint.CouldNotCheck, hints[nothingToCompare.Id]);
        Assert.Equal(DeletionReviewHint.RecordNotFound, hints[notFound.Id]);
        Assert.Equal(DeletionReviewHint.CouldNotCheck, hints[noIdentity.Id]);

        Assert.Equal(1, _sonarr.GetSeriesCalls);
        Assert.Equal(0, _radarr.GetMoviesCalls);
    }

    [Fact]
    public async Task GetHintsAsync_WhenRadarrFails_MoviesCouldNotCheckWhileSeriesHintsStillWork()
    {
        _radarr.Failure = new HttpRequestException("Synthetic failure.");
        _sonarr.Series = [SonarrSeries(7, 101, 201)];

        var first = Movie(DeletionAuditOutcome.Pending, true);

        var second = Movie(DeletionAuditOutcome.Failed, true) with
        {
            ManagerId = 43,
        };

        var series = Series(DeletionAuditOutcome.Pending, true);

        var hints = await Service().GetHintsAsync([first, series, second]);

        Assert.Equal(DeletionReviewHint.CouldNotCheck, hints[first.Id]);
        Assert.Equal(DeletionReviewHint.CouldNotCheck, hints[second.Id]);
        Assert.Equal(DeletionReviewHint.RecordPresent, hints[series.Id]);
        Assert.Equal(1, _radarr.GetMoviesCalls);
    }

    [Fact]
    public async Task GetHintsAsync_WhenSonarrFails_SeriesCouldNotCheckWhileMovieHintsStillWork()
    {
        _sonarr.Failure = new TimeoutException();
        _radarr.Movies = [RadarrMovie(42, 603)];

        var movie = Movie(DeletionAuditOutcome.Pending, true);
        var series = Series(DeletionAuditOutcome.Pending, true);

        var hints = await Service().GetHintsAsync([movie, series]);

        Assert.Equal(DeletionReviewHint.RecordPresent, hints[movie.Id]);
        Assert.Equal(DeletionReviewHint.CouldNotCheck, hints[series.Id]);
    }

    [Fact]
    public async Task GetHintsAsync_WhenTheCallerCancels_PropagatesTheCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        _radarr.Failure = new OperationCanceledException(cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service().GetHintsAsync([Movie(DeletionAuditOutcome.Pending, true)], cancellation.Token));
    }

    [Fact]
    public async Task GetHintsAsync_OnlySeriesEntries_NeverCallsRadarr()
    {
        _sonarr.Series = [SonarrSeries(7, 101, 201)];

        await Service()
            .GetHintsAsync([Series(DeletionAuditOutcome.Pending, true), Series(DeletionAuditOutcome.Failed, true)]);

        Assert.Equal(0, _radarr.GetMoviesCalls);
        Assert.Equal(1, _sonarr.GetSeriesCalls);
    }

    [Fact]
    public async Task GetHintsAsync_RadarrReportsNoTmdbId_CouldNotCheck()
    {
        // Radarr reports a missing TMDb ID as 0: that is unverifiable, not other media.
        _radarr.Movies = [RadarrMovie(42, 0)];
        var movie = Movie(DeletionAuditOutcome.Pending, true);

        var hints = await Service().GetHintsAsync([movie]);

        Assert.Equal(DeletionReviewHint.CouldNotCheck, hints[movie.Id]);
    }

    [Fact]
    public async Task GetHintsAsync_SonarrReportsAZeroId_ComparesOnlyKnownIds()
    {
        _sonarr.Series = [SonarrSeries(7, 101, 0), SonarrSeries(9, 0, 0)];
        var tmdbZero = Series(DeletionAuditOutcome.Pending, true);

        var bothZero = Series(DeletionAuditOutcome.Pending, true) with
        {
            ManagerId = 9,
        };

        var hints = await Service().GetHintsAsync([tmdbZero, bothZero]);

        Assert.Equal(DeletionReviewHint.RecordPresent, hints[tmdbZero.Id]);
        Assert.Equal(DeletionReviewHint.CouldNotCheck, hints[bothZero.Id]);
    }

    [Fact]
    public async Task GetHintsAsync_EmptyList_MakesNoCalls()
    {
        Assert.Empty(await Service().GetHintsAsync([]));

        Assert.Equal(0, _radarr.GetMoviesCalls);
        Assert.Equal(0, _sonarr.GetSeriesCalls);
    }

    private DeletionReviewService Service() =>
        new(_store, _live, _radarr, _sonarr, new FrozenClock(Now));

    private DeletionAuditor Auditor() =>
        new(_store,
            new AllowingDeletionSessionGate(),
            new DeletionTargetLocks(),
            _live,
            new FrozenClock(Now),
            NullLogger<DeletionAuditor>.Instance);

    private static DeletionAuditEntry Movie(DeletionAuditOutcome outcome, bool sent) =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = 42,
            TmdbId = 603,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Now,
            Outcome = outcome,
            DeleteRequestSent = sent,
        };

    private static DeletionAuditEntry Series(DeletionAuditOutcome outcome, bool sent) =>
        Movie(outcome, sent) with
        {
            MediaKind = DeletionMediaKind.Series,
            ManagerId = 7,
            TvdbId = 101,
            TmdbId = 201,
        };

    private static RadarrMovie RadarrMovie(int id, int tmdbId) =>
        new()
        {
            Id = id,
            TmdbId = tmdbId,
            Title = "Synthetic Movie",
        };

    private static SonarrSeries SonarrSeries(int id, int? tvdbId, int? tmdbId) =>
        new()
        {
            Id = id,
            TvdbId = tvdbId,
            TmdbId = tmdbId,
            Title = "Synthetic Series",
        };

    /// <summary>A Radarr client that serves a fixed catalog, or fails, and counts catalog reads.</summary>
    private sealed class RadarrMoviesClient : IRadarrClient
    {
        public IReadOnlyList<RadarrMovie> Movies { get; set; } = [];

        public Exception? Failure { get; set; }

        public int GetMoviesCalls { get; private set; }

        public Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default)
        {
            GetMoviesCalls++;

            return Failure is null
                ? Task.FromResult(Movies.ToArray())
                : Task.FromException<RadarrMovie[]>(Failure);
        }

        public Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Review hints never read import lists.");

        public Task<RadarrMediaManagementSettings> GetMediaManagementSettingsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Review hints never delete.");
    }
}
