using Cleanarr.Application.Deletion;

namespace Cleanarr.Application.Tests.Storage;

/// <summary>
///     An audit history that classifies its attempts with the real <see cref="DeletionChanges.Classify" /> rule, records
///     each read, and can fail.
/// </summary>
internal sealed class FakeDeletionHistory : IDeletionAuditHistory
{
    public List<(DeletionMediaKind Kind, DeletionAttemptChange Change)> Attempts { get; } = [];

    public List<(DateTimeOffset Since, IReadOnlySet<DeletionMediaKind> Kinds)> Reads { get; } = [];

    public Exception? Failure { get; set; }

    /// <summary>Adds a Movie attempt on <paramref name="radarrId" />.</summary>
    public FakeDeletionHistory AddMovie(
        int radarrId,
        DeletionAuditOutcome outcome,
        bool deleteRequestSent,
        DateTimeOffset? completedUtc,
        DateTimeOffset? reviewedUtc = null)
    {
        Attempts.Add((DeletionMediaKind.Movie,
            new(radarrId, outcome, deleteRequestSent, completedUtc, reviewedUtc)));

        return this;
    }

    public Task<IReadOnlyList<DeletionAuditEntry>> GetRecentAsync(
        int limit,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<DeletionAuditEntry>> GetLatestSeasonAttemptsAsync(
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<DeletionChangedTargets> GetSentSinceAsync(
        DateTimeOffset since,
        IReadOnlySet<DeletionMediaKind> kinds,
        CancellationToken cancellationToken = default)
    {
        Reads.Add((since, kinds));

        if (Failure is not null)
            return Task.FromException<DeletionChangedTargets>(Failure);

        return Task.FromResult(DeletionChanges.Classify(Attempts
                .Where(attempt => kinds.Contains(attempt.Kind))
                .Select(attempt => attempt.Change)
                .ToList(),
            since));
    }
}
