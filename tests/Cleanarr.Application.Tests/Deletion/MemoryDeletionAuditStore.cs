using Cleanarr.Application.Deletion;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>
///     An in-memory audit store that can fail individual writes and logs every successful one. It enforces the same
///     one-way transitions as <c>DeletionAuditRepository</c>, so the auditor tests cannot pass against a laxer store. It
///     is safe for the concurrent attempts of the target-lock tests.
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

    /// <summary>Returns the exception for a write-ahead, or null to save it.</summary>
    public Func<DeletionAuditEntry, Exception?> AddWithStepsFailure { get; set; } = _ => null;

    /// <summary>Returns the exception for a step's Planned-to-Sent write, by position, or null to save it.</summary>
    public Func<int, Exception?> MarkSentFailure { get; set; } = _ => null;

    /// <summary>Returns the exception for a step's result write, by position, or null to save it.</summary>
    public Func<int, Exception?> RecordResultFailure { get; set; } = _ => null;

    public Exception? NotAttemptedFailure { get; set; }

    public Exception? CompleteStepsFailure { get; set; }

    /// <summary>Runs at the start of every stepped outcome write, Refused included.</summary>
    public Action? OnCompleteSteps { get; set; }

    public Exception? CompleteRefusedFailure { get; set; }

    /// <summary>Every successful write, in order, as "kind:position" or "kind".</summary>
    public IReadOnlyList<string> Writes
    {
        get
        {
            lock (_entries)
                return [.. _writes];
        }
    }

    private readonly List<string> _writes = [];

    public Task AddAsync(DeletionAuditEntry entry, CancellationToken cancellationToken = default)
    {
        if (AddFailure(entry) is { } failure)
            return Task.FromException(failure);

        if (entry.Steps.Count > 0)
            return Task.FromException(new ArgumentException("Steps are saved by the write-ahead."));

        lock (_entries)
        {
            if (_entries.Any(existing => existing.Id == entry.Id))
                return Task.FromException(new InvalidOperationException("Duplicate audit ID."));

            _entries.Add(entry);
            _writes.Add("add");
        }

        return Task.CompletedTask;
    }

    public Task AddWithStepsAsync(DeletionAuditEntry entry, CancellationToken cancellationToken = default)
    {
        if (AddWithStepsFailure(entry) is { } failure)
            return Task.FromException(failure);

        if (entry.Outcome != DeletionAuditOutcome.Pending ||
            entry.DeleteRequestSent ||
            entry.Steps.Count == 0 ||
            entry.Steps.Any(step => step.State != DeletionStepState.Planned ||
                                    (step.Kind == DeletionStepKind.DeleteEpisodeFile
                                        ? step.EpisodeFileId is not > 0
                                        : step.EpisodeCount is not > 0)))
            return Task.FromException(new ArgumentException("Not a write-ahead."));

        lock (_entries)
        {
            if (_entries.Any(existing => existing.Id == entry.Id))
                return Task.FromException(new InvalidOperationException("Duplicate audit ID."));

            _entries.Add(entry);
            _writes.Add("add-steps");
        }

        return Task.CompletedTask;
    }

    public Task MarkStepSentAsync(
        Guid auditId,
        int position,
        DateTimeOffset updatedUtc,
        CancellationToken cancellationToken = default)
    {
        if (MarkSentFailure(position) is { } failure)
            return Task.FromException(failure);

        lock (_entries)
        {
            var index = _entries.FindIndex(entry => entry.Id == auditId && entry.Outcome == DeletionAuditOutcome.Pending);

            if (index < 0 || _entries[index].Steps.ElementAtOrDefault(position) is not
                    { State: DeletionStepState.Planned } step)
                return Task.FromException(new InvalidOperationException("Not a planned step of a pending entry."));

            _entries[index] = WithStep(_entries[index],
                    step with
                    {
                        State = DeletionStepState.Sent,
                        UpdatedUtc = updatedUtc,
                    }) with
                {
                    DeleteRequestSent = _entries[index].DeleteRequestSent ||
                                        step.Kind == DeletionStepKind.DeleteEpisodeFile,
                };

            _writes.Add($"sent:{position}");
        }

        return Task.CompletedTask;
    }

    public Task RecordStepResultAsync(
        Guid auditId,
        int position,
        DeletionStepState state,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset updatedUtc,
        CancellationToken cancellationToken = default)
    {
        if (RecordResultFailure(position) is { } failure)
            return Task.FromException(failure);

        if (state is not (DeletionStepState.Succeeded or DeletionStepState.AlreadyAbsent or DeletionStepState.Failed
            or DeletionStepState.Unknown))
            return Task.FromException(new ArgumentOutOfRangeException(nameof(state)));

        lock (_entries)
        {
            var index = _entries.FindIndex(entry => entry.Id == auditId);

            if (index < 0 || _entries[index].Steps.ElementAtOrDefault(position) is not
                    { State: DeletionStepState.Sent } step)
                return Task.FromException(new InvalidOperationException("Not a sent step."));

            _entries[index] = WithStep(_entries[index],
                step with
                {
                    State = state,
                    FailureCategory = failureCategory,
                    UpdatedUtc = updatedUtc,
                });

            _writes.Add($"result:{position}");
        }

        return Task.CompletedTask;
    }

    public Task<int> MarkStepsNotAttemptedAsync(
        Guid auditId,
        int fromPosition,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset updatedUtc,
        CancellationToken cancellationToken = default)
    {
        if (NotAttemptedFailure is not null)
            return Task.FromException<int>(NotAttemptedFailure);

        lock (_entries)
        {
            var index = _entries.FindIndex(entry => entry.Id == auditId);

            if (index < 0)
                return Task.FromResult(0);

            var changed = 0;

            foreach (var step in _entries[index].Steps.Where(step =>
                         step.Position >= fromPosition && step.State == DeletionStepState.Planned))
            {
                _entries[index] = WithStep(_entries[index],
                    step with
                    {
                        State = DeletionStepState.NotAttempted,
                        FailureCategory = failureCategory,
                        UpdatedUtc = updatedUtc,
                    });

                changed++;
            }

            _writes.Add($"not-attempted:{fromPosition}");

            return Task.FromResult(changed);
        }
    }

    public Task CompleteStepsAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? failureCategory,
        DeletionPostCheck? postCheck,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        OnCompleteSteps?.Invoke();

        if (CompleteStepsFailure is not null)
            return Task.FromException(CompleteStepsFailure);

        if (outcome is not (DeletionAuditOutcome.Deleted or DeletionAuditOutcome.Incomplete
            or DeletionAuditOutcome.Failed))
            return Task.FromException(new ArgumentOutOfRangeException(nameof(outcome)));

        lock (_entries)
        {
            var index = _entries.FindIndex(entry =>
                entry.Id == id && entry.Outcome == DeletionAuditOutcome.Pending && entry.Steps.Count > 0);

            if (index < 0)
                return Task.FromException(new InvalidOperationException("No pending stepped audit entry."));

            _entries[index] = _entries[index] with
            {
                Outcome = outcome,
                FailureCategory = failureCategory,
                PostCheckRemainingFileCount = postCheck?.RemainingFileCount,
                PostCheckNewFileCount = postCheck?.NewFileCount,
                CompletedUtc = completedUtc,
            };

            _writes.Add("complete-steps");
        }

        return Task.CompletedTask;
    }

    public Task CompleteRefusedAsync(
        Guid id,
        DeletionFailureCategory failureCategory,
        string reason,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        OnCompleteSteps?.Invoke();

        if (CompleteRefusedFailure is not null)
            return Task.FromException(CompleteRefusedFailure);

        lock (_entries)
        {
            var index = _entries.FindIndex(entry => entry.Id == id &&
                                                    entry.Outcome == DeletionAuditOutcome.Pending &&
                                                    !entry.DeleteRequestSent &&
                                                    entry.Steps.Count > 0);

            if (index < 0)
                return Task.FromException(new InvalidOperationException("Cannot refuse this entry."));

            _entries[index] = _entries[index] with
            {
                Outcome = DeletionAuditOutcome.Refused,
                FailureCategory = failureCategory,
                RefusalReasons = [reason],
                CompletedUtc = completedUtc,
            };

            _writes.Add("complete-refused");
        }

        return Task.CompletedTask;
    }

    private static DeletionAuditEntry WithStep(DeletionAuditEntry entry, DeletionAuditStep step) =>
        entry with
        {
            Steps = entry
                .Steps
                .Select(existing => existing.Position == step.Position
                    ? step
                    : existing)
                .ToList(),
        };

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

        if (outcome is not (DeletionAuditOutcome.Deleted or DeletionAuditOutcome.Failed))
            return Task.FromException(new ArgumentOutOfRangeException(nameof(outcome)));

        lock (_entries)
        {
            var index = _entries.FindIndex(entry =>
                entry.Id == id && entry.Outcome == DeletionAuditOutcome.Pending && entry.Steps.Count == 0);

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

    public Task<IReadOnlyList<DeletionAuditEntry>> GetLatestSeasonAttemptsAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DeletionAuditEntry>>(Entries
            .Select((entry, index) => (entry, index))
            .Where(pair => pair.entry.MediaKind == DeletionMediaKind.Season)
            .GroupBy(pair => (pair.entry.ManagerId, pair.entry.SeasonNumber))
            .Select(group => group
                .OrderByDescending(pair => pair.entry.AttemptedUtc)
                .ThenByDescending(pair => pair.index)
                .First()
                .entry)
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

    private readonly Dictionary<Guid, SeerrClearSummary> _followUps = [];

    public Exception? AddFollowUpFailure { get; set; }

    public Exception? MarkFollowUpSentFailure { get; set; }

    public Exception? CompleteFollowUpFailure { get; set; }

    /// <summary>Runs at the start of every follow-up result write.</summary>
    public Action? OnCompleteFollowUp { get; set; }

    /// <summary>Every Seerr clear row, by audit entry ID.</summary>
    public IReadOnlyDictionary<Guid, SeerrClearSummary> FollowUps
    {
        get
        {
            lock (_entries)
                return new Dictionary<Guid, SeerrClearSummary>(_followUps);
        }
    }

    public Task AddFollowUpAsync(DeletionAuditFollowUp followUp, CancellationToken cancellationToken = default)
    {
        // The auditor writes follow-ups with no token; a cancelled token here means it passed the caller's.
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);

        if (AddFollowUpFailure is not null)
            return Task.FromException(AddFollowUpFailure);

        lock (_entries)
        {
            if (!_entries.Any(entry => entry.Id == followUp.AuditEntryId &&
                                       entry.Outcome == DeletionAuditOutcome.Deleted &&
                                       entry.MediaKind is DeletionMediaKind.Movie or DeletionMediaKind.Series))
                return Task.FromException(new InvalidOperationException("Not a deleted movie or series entry."));

            if (!_followUps.TryAdd(followUp.AuditEntryId,
                    new()
                    {
                        State = SeerrClearState.Planned,
                        PolicyVersion = followUp.PolicyVersion,
                        PlannedUtc = followUp.PlannedUtc,
                    }))
                return Task.FromException(new InvalidOperationException("Duplicate follow-up."));

            _writes.Add("followup-add");
        }

        return Task.CompletedTask;
    }

    public Task MarkFollowUpSentAsync(
        Guid auditEntryId,
        DeletionFollowUpKind kind,
        int seerrMediaId,
        DateTimeOffset sentUtc,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);

        if (MarkFollowUpSentFailure is not null)
            return Task.FromException(MarkFollowUpSentFailure);

        lock (_entries)
        {
            if (seerrMediaId <= 0 ||
                !_followUps.TryGetValue(auditEntryId, out var row) ||
                row.State != SeerrClearState.Planned)
                return Task.FromException(new InvalidOperationException("Not a planned follow-up."));

            _followUps[auditEntryId] = row with
            {
                State = SeerrClearState.Sent,
                SeerrMediaId = seerrMediaId,
                SentUtc = sentUtc,
            };

            _writes.Add("followup-sent");
        }

        return Task.CompletedTask;
    }

    public Task CompleteFollowUpAsync(
        Guid auditEntryId,
        DeletionFollowUpKind kind,
        SeerrClearState expectedState,
        SeerrClearResult result,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        OnCompleteFollowUp?.Invoke();

        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);

        if (CompleteFollowUpFailure is not null)
            return Task.FromException(CompleteFollowUpFailure);

        if (!result.IsValidFrom(expectedState))
            return Task.FromException(new ArgumentException("Not a valid follow-up transition."));

        lock (_entries)
        {
            if (!_followUps.TryGetValue(auditEntryId, out var row) || row.State != expectedState)
                return Task.FromException(new InvalidOperationException("Not in the expected state."));

            _followUps[auditEntryId] = row with
            {
                State = result.State,
                Reason = result.Reason,
                FailureCategory = result.FailureCategory,
                CompletedUtc = completedUtc,
            };

            _writes.Add("followup-complete");
        }

        return Task.CompletedTask;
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
