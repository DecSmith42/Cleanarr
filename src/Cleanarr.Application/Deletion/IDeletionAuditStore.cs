namespace Cleanarr.Application.Deletion;

/// <summary>Read-only access to the deletion audit trail.</summary>
public interface IDeletionAuditHistory
{
    /// <summary>Returns up to <paramref name="limit" /> entries, most recent attempt first.</summary>
    Task<IReadOnlyList<DeletionAuditEntry>> GetRecentAsync(int limit, CancellationToken cancellationToken = default);
}

/// <summary>
///     Persists deletion audit entries. Implemented by infrastructure (EF Core/SQLite). Entries are append-only: the
///     only permitted change is recording the outcome of a pending entry, once.
/// </summary>
public interface IDeletionAuditStore : IDeletionAuditHistory
{
    /// <summary>Saves a new entry, throwing when it cannot be persisted.</summary>
    Task AddAsync(DeletionAuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Records the outcome of a <see cref="DeletionAuditOutcome.Pending" /> entry. Throws when the entry does not
    ///     exist or already has an outcome.
    /// </summary>
    Task CompleteAsync(
        Guid id,
        DeletionAuditOutcome outcome,
        DeletionFailureCategory? failureCategory,
        DateTimeOffset completedUtc,
        CancellationToken cancellationToken = default);
}
