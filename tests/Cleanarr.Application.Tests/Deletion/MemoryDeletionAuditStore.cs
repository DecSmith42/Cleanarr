using Cleanarr.Application.Deletion;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>
///     An in-memory audit store that can fail individual writes and logs every successful one. It is safe for the
///     concurrent attempts of the target-lock tests.
/// </summary>
internal sealed class MemoryDeletionAuditStore : IDeletionAuditStore
{
    private readonly List<DeletionAuditEntry> _entries = [];

    public IReadOnlyList<DeletionAuditEntry> Entries
    {
        get
        {
            lock (_entries)
                return [.. _entries];
        }
    }

    /// <summary>Returns the exception for an add, or null to save it.</summary>
    public Func<DeletionAuditEntry, Exception?> AddFailure { get; set; } = _ => null;

    public Exception? CompleteFailure { get; set; }

    /// <summary>Runs at the start of every outcome write.</summary>
    public Action? OnComplete { get; set; }

    public DeletionAuditEntry Single() =>
        Assert.Single(Entries);

    public Task AddAsync(DeletionAuditEntry entry, CancellationToken cancellationToken = default)
    {
        if (AddFailure(entry) is { } failure)
            return Task.FromException(failure);

        lock (_entries)
        {
            if (_entries.Any(existing => existing.Id == entry.Id))
                return Task.FromException(new InvalidOperationException("Duplicate audit ID."));

            _entries.Add(entry);
        }

        return Task.CompletedTask;
    }

    public Task CompleteAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        OnComplete?.Invoke();

        if (CompleteFailure is not null)
            return Task.FromException(CompleteFailure);

        lock (_entries)
        {
            var index = _entries.FindIndex(entry => entry.Id == id && entry.Outcome == DeletionAuditOutcome.Pending);

            if (index < 0)
                return Task.FromException(new InvalidOperationException("No pending audit entry."));

            _entries[index] = _entries[index] with
            {
                Outcome = outcome,
                FailureCategory = failureCategory,
                CompletedUtc = completedUtc,
            };
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DeletionAuditEntry>> GetRecentAsync(
        int limit,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DeletionAuditEntry>>(Entries
            .AsEnumerable()
            .Reverse()
            .Take(limit)
            .ToList());

    private readonly Dictionary<Guid, DeletionAuditReview> _reviews = [];

    public IReadOnlyList<DeletionAuditReview> Reviews
    {
        get
        {
            lock (_entries)
                return [.. _reviews.Values];
        }
    }

    public Task<IReadOnlyList<DeletionAuditEntry>> GetUnresolvedSentAttemptsAsync(
        IReadOnlySet<DeletionMediaKind>? kinds,
        CancellationToken cancellationToken = default)
    {
        lock (_entries)
            return Task.FromResult<IReadOnlyList<DeletionAuditEntry>>(_entries
                .Where(entry => DeletionAttemptResolution.MayNeedReview(entry.Outcome, entry.DeleteRequestSent))
                .Where(entry => kinds is null || kinds.Contains(entry.MediaKind))
                .Where(entry => !_reviews.ContainsKey(entry.Id))
                .ToList());
    }

    public Task<DeletionChangedTargets> GetSentSinceAsync(
        DateTimeOffset since,
        IReadOnlySet<DeletionMediaKind> kinds,
        CancellationToken cancellationToken = default)
    {
        lock (_entries)
            return Task.FromResult(DeletionChanges.Classify(_entries
                    .Where(entry => kinds.Contains(entry.MediaKind))
                    .Select(entry => new DeletionAttemptChange(entry.ManagerId,
                        entry.Outcome,
                        entry.DeleteRequestSent,
                        entry.CompletedUtc,
                        _reviews.GetValueOrDefault(entry.Id)?.ReviewedUtc))
                    .ToList(),
                since));
    }

    public Task<bool> HasDeletedIdentityAsync(
        DeletionMediaKind kind,
        int? tmdbId,
        int? tvdbId,
        CancellationToken cancellationToken = default)
    {
        lock (_entries)
            return Task.FromResult(_entries.Any(entry =>
                entry.MediaKind == kind &&
                ((tmdbId is not null && entry.TmdbId == tmdbId) || (tvdbId is not null && entry.TvdbId == tvdbId)) &&
                (entry.Outcome == DeletionAuditOutcome.Deleted ||
                 (_reviews.TryGetValue(entry.Id, out var review) &&
                  review.Resolution == DeletionAuditResolution.ConfirmedDeleted))));
    }

    public Task AddReviewAsync(DeletionAuditReview review, CancellationToken cancellationToken = default)
    {
        lock (_entries)
        {
            var entry = _entries.FirstOrDefault(existing => existing.Id == review.AuditId);

            if (entry is null || !DeletionAttemptResolution.MayNeedReview(entry.Outcome, entry.DeleteRequestSent))
                return Task.FromException(new DeletionReviewRejectedException("Not unresolved."));

            if (!_reviews.TryAdd(review.AuditId, review))
                return Task.FromException(new DeletionReviewRejectedException("Already reviewed."));
        }

        return Task.CompletedTask;
    }
}
