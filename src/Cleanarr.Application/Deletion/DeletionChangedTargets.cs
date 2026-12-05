namespace Cleanarr.Application.Deletion;

/// <summary>
///     The manager IDs (Sonarr series IDs for TV, Radarr movie IDs for movies) whose ranked data a deletion attempt may
///     have made out of date (design 06 D17 and section 9). The two sets are disjoint: an ID with a pending attempt is only in
///     <see cref="Pending" />.
/// </summary>
/// <param name="Completed">
///     IDs with a completed attempt that sent a DELETE (or a reviewed Pending attempt) after the given time. They stop
///     counting at the next ranking run that starts after the attempt completed or was reviewed.
/// </param>
/// <param name="Pending">
///     IDs with a Pending attempt that has no review, whatever its age: it may still send, or may already have sent, a
///     DELETE.
/// </param>
public sealed record DeletionChangedTargets(IReadOnlySet<int> Completed, IReadOnlySet<int> Pending)
{
    public static DeletionChangedTargets None { get; } = new(new HashSet<int>(), new HashSet<int>());

    /// <summary>True when the ID is in either set.</summary>
    public bool Contains(int managerId) =>
        Completed.Contains(managerId) || Pending.Contains(managerId);
}

/// <summary>What <see cref="DeletionChanges.Classify" /> needs from one audit entry and its review.</summary>
public sealed record DeletionAttemptChange(
    int ManagerId,
    DeletionAuditOutcome Outcome,
    bool DeleteRequestSent,
    DateTimeOffset? CompletedUtc,
    DateTimeOffset? ReviewedUtc
);

/// <summary>The one statement of the D17 rule, used by every <see cref="IDeletionAuditHistory" />.</summary>
public static class DeletionChanges
{
    /// <summary>
    ///     Classifies audit entries against <paramref name="since" />, the start of the ranking run whose snapshots are
    ///     being previewed. The key is never <c>AttemptedUtc</c>: an attempt that started before the run can still delete
    ///     during or after the run's Sonarr or Radarr read. A completed attempt counts only when it sent a DELETE and completed at
    ///     or after <paramref name="since" />, so a refusal written straight as final (a busy lock included) never
    ///     counts. A reviewed Pending attempt counts as completed when it was reviewed.
    /// </summary>
    public static DeletionChangedTargets Classify(IEnumerable<DeletionAttemptChange> attempts, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(attempts);

        HashSet<int> completed = [];
        HashSet<int> pending = [];

        foreach (var attempt in attempts)
        {
            if (attempt.Outcome == DeletionAuditOutcome.Pending)
            {
                if (attempt.ReviewedUtc is not { } reviewed)
                    pending.Add(attempt.ManagerId);
                else if (reviewed >= since)
                    completed.Add(attempt.ManagerId);
            }
            else if (attempt.DeleteRequestSent && attempt.CompletedUtc is { } done && done >= since)
            {
                completed.Add(attempt.ManagerId);
            }
        }

        completed.ExceptWith(pending);

        return new(completed, pending);
    }
}
