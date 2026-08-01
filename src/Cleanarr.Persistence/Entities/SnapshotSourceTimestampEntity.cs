namespace Cleanarr.Persistence.Entities;

/// <summary>EF Core entity recording, per source system, the instant the data behind a ranking snapshot was retrieved.</summary>
public sealed class SnapshotSourceTimestampEntity
{
    public Guid Id { get; set; }

    public Guid SnapshotId { get; set; }

    public string SourceName { get; set; } = string.Empty;

    public DateTimeOffset? TimestampUtc { get; set; }

    public RankingSnapshotEntity Snapshot { get; set; } = null!;
}
