using Cleanarr.Application.Deletion;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>An in-memory audit store that can fail individual writes and logs every successful one.</summary>
internal sealed class MemoryDeletionAuditStore : IDeletionAuditStore
{
    private readonly List<DeletionAuditEntry> _entries = [];

    public IReadOnlyList<DeletionAuditEntry> Entries => _entries;

    /// <summary>Returns the exception for an add, or null to save it.</summary>
    public Func<DeletionAuditEntry, Exception?> AddFailure { get; set; } = _ => null;

    public Exception? CompleteFailure { get; set; }

    public DeletionAuditEntry Single() =>
        Assert.Single(_entries);

    public Task AddAsync(DeletionAuditEntry entry, CancellationToken cancellationToken = default)
    {
        if (AddFailure(entry) is { } failure)
            return Task.FromException(failure);

        if (_entries.Any(existing => existing.Id == entry.Id))
            return Task.FromException(new InvalidOperationException("Duplicate audit ID."));

        _entries.Add(entry);

        return Task.CompletedTask;
    }

    public Task CompleteAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default)
    {
        if (CompleteFailure is not null)
            return Task.FromException(CompleteFailure);

        var index = _entries.FindIndex(entry => entry.Id == id && entry.Outcome == DeletionAuditOutcome.Pending);

        if (index < 0)
            return Task.FromException(new InvalidOperationException("No pending audit entry."));

        _entries[index] = _entries[index] with
        {
            Outcome = outcome,
            FailureCategory = failureCategory,
            CompletedUtc = completedUtc,
        };

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DeletionAuditEntry>> GetRecentAsync(
        int limit,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DeletionAuditEntry>>(_entries
            .AsEnumerable()
            .Reverse()
            .Take(limit)
            .ToList());
}
